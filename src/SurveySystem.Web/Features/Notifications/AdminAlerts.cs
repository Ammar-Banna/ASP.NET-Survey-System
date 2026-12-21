using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Notifications;

public sealed class AlertOptions
{
    /// <summary>Where operational alerts go. Empty = alerts off.</summary>
    public string AdminEmail { get; set; } = "";
    /// <summary>Alerts share the e-mail provider's daily quota with real users' mail, so they are capped hard.</summary>
    public int MaxPerDay { get; set; } = 5;
}

public sealed record AlertEmail(string To, string Subject, string Body);

/// <summary>
/// Queues an operational alert for the admin through the outbox: at most once per problem per day and
/// at most <see cref="AlertOptions.MaxPerDay"/> a day in total, so an error storm cannot exhaust the e-mail quota (D-21).
/// </summary>
public sealed class AdminAlerts(Db db, IOptions<AlertOptions> options, ILogger<AdminAlerts> logger)
{
    public bool Enabled => !string.IsNullOrWhiteSpace(options.Value.AdminEmail);

    public async Task<bool> RaiseAsync(string key, string subject, string body, CancellationToken ct = default)
    {
        if (!Enabled) return false;
        var dedup = $"admin-alert:{key}:{DateTime.UtcNow:yyyyMMdd}";
        if (dedup.Length > 100) dedup = dedup[..100];
        var payload = JsonSerializer.Serialize(new AlertEmail(options.Value.AdminEmail.Trim(), subject, body));
        try
        {
            await using var c = await db.OpenAsync(ct);
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
            // An application lock makes instances take turns on the daily count. The count itself skips locked rows:
            // a serializable range lock here would block every survey answer queuing its confirmation mail.
            await c.ExecuteAsync(new CommandDefinition(
                "EXEC sp_getapplock @Resource = 'admin-alerts', @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000",
                transaction: tx, cancellationToken: ct));
            var queued = await c.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.OutboxMessages (MessageType, Payload, DedupKey)
                SELECT 'admin-alert', @payload, @dedup
                 WHERE NOT EXISTS (SELECT 1 FROM dbo.OutboxMessages WHERE DedupKey = @dedup)
                   AND (SELECT COUNT(*) FROM dbo.OutboxMessages WITH (READPAST)
                         WHERE MessageType = 'admin-alert' AND CreatedAt >= CAST(CAST(SYSUTCDATETIME() AS DATE) AS DATETIME2(3))) < @max
                """, new { payload, dedup = Db.Key(dedup), max = options.Value.MaxPerDay }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return queued == 1;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { return false; }   // another instance queued it first
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not queue admin alert {Key}", key);
            return false;
        }
    }
}
