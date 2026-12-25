using Dapper;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Notifications;

/// <summary>
/// Data minimisation: deletes responses past the retention period, delivered/dead outbox rows
/// (they contain e-mail addresses) and logged errors after 14 days, trashed surveys after 7 days, and audit events after 1 year. Idempotent, batched,
/// safe if several instances run it concurrently.
/// </summary>
public sealed class RetentionWorker(Db db, IOptions<SurveyOptions> options, IOptions<PlatformOptions> platform, ILogger<RetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { logger.LogError(ex, "Retention run failed"); }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var total = 0;
        if (options.Value.RetentionDays > 0)
        {
            int n;
            do
            {
                n = await connection.ExecuteAsync(new CommandDefinition(
                    "DELETE TOP (500) FROM dbo.SurveyResponses WHERE SubmissionDate < DATEADD(DAY, -@days, SYSUTCDATETIME())",
                    new { days = options.Value.RetentionDays }, cancellationToken: ct));
                total += n;
            } while (n == 500);
        }
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.OutboxMessages WHERE Status IN (1, 2) AND ProcessedAt < DATEADD(DAY, -14, SYSUTCDATETIME())", cancellationToken: ct));
        // Accounts never verified within the grace period, and spent/expired tokens.
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.Accounts WHERE EmailVerifiedAt IS NULL AND CreatedAt < DATEADD(DAY, -@days, SYSUTCDATETIME())",
            new { days = Math.Max(1, platform.Value.UnverifiedAccountDays) }, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.AccountTokens WHERE ExpiresAt < DATEADD(DAY, -1, SYSUTCDATETIME())", cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.AuditEvents WHERE OccurredAt < DATEADD(DAY, -365, SYSUTCDATETIME())", cancellationToken: ct));
        // Surveys past the 7-day trash (D-19), a few at a time: each one cascades to all of its answers.
        int purged;
        do
        {
            purged = await connection.ExecuteAsync(new CommandDefinition(
                "DELETE TOP (20) FROM dbo.Surveys WHERE DeletedAt < DATEADD(DAY, -7, SYSUTCDATETIME())", commandTimeout: 120, cancellationToken: ct));
        } while (purged == 20);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.ErrorLog WHERE OccurredAt < DATEADD(DAY, -14, SYSUTCDATETIME())", cancellationToken: ct));
        if (total > 0) logger.LogInformation("Retention deleted {Count} expired responses", total);
        return total;
    }
}
