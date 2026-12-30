using System.Diagnostics;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Notifications;

/// <summary>
/// Drains dbo.OutboxMessages. Safe with N instances: rows are claimed with UPDLOCK+READPAST and a lease.
/// Retries with exponential backoff + jitter; after MaxAttempts a message becomes "dead" (Status=2) and is
/// surfaced on /Admin/Outbox and in the outbox.dead metric. A circuit breaker stops hammering a failing SMTP
/// server, and a hard daily cap bounds cost/abuse even if the form is flooded.
/// </summary>
public sealed class OutboxWorker(
    Db db,
    IEmailSender sender,
    MailComposer composer,
    IOptions<OutboxOptions> outboxOptions,
    IOptions<EmailOptions> emailOptions,
    AppMetrics metrics,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    private readonly CircuitBreakerStateProvider _breakerState = new();
    private ResiliencePipeline? _pipeline;

    private int SendTimeoutSeconds => emailOptions.Value.Smtp.TimeoutSeconds + 5;

    private ResiliencePipeline Pipeline => _pipeline ??= new ResiliencePipelineBuilder()
        .AddCircuitBreaker(new CircuitBreakerStrategyOptions
        {
            FailureRatio = 0.5,
            MinimumThroughput = 3,
            SamplingDuration = TimeSpan.FromSeconds(60),
            BreakDuration = TimeSpan.FromSeconds(60),
            StateProvider = _breakerState,
            OnOpened = _ => { logger.LogWarning("E-mail circuit opened: pausing deliveries for 60s"); return default; },
            OnClosed = _ => { logger.LogInformation("E-mail circuit closed"); return default; },
        })
        .AddTimeout(TimeSpan.FromSeconds(SendTimeoutSeconds))
        .Build();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!outboxOptions.Value.Enabled) return;
        var delay = TimeSpan.FromSeconds(outboxOptions.Value.PollSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox cycle failed");
            }
            await Task.Delay(delay, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    /// <summary>Sends one batch. Returns how many messages were claimed.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var allowance = await AllowanceAsync(connection);
        if (allowance <= 0 || _breakerState.CircuitState is CircuitState.Open or CircuitState.Isolated) return 0;

        var claimed = await ClaimAsync(connection, Math.Min(outboxOptions.Value.BatchSize, allowance));
        // Another instance may pick up a message once its lease ends. So a slow mail server must not keep us sending that long:
        // whatever cannot start in time goes back untouched.
        var startBefore = outboxOptions.Value.LeaseSeconds - SendTimeoutSeconds;
        var elapsed = Stopwatch.StartNew();
        for (var i = 0; i < claimed.Count; i++)
        {
            if (i > 0 && elapsed.Elapsed.TotalSeconds > startBefore)
            {
                await connection.ExecuteAsync(
                    "UPDATE dbo.OutboxMessages SET LockedUntil = NULL, Attempts = Attempts - 1 WHERE MessageID IN @ids AND Status = 0",
                    new { ids = claimed.Skip(i).Select(m => m.MessageID).ToArray() });
                break;
            }
            if (!await DeliverAsync(connection, claimed[i], ct)) break;
        }
        return claimed.Count;
    }

    /// <summary>How many more messages may go out today; also refreshes the gauges.</summary>
    private async Task<int> AllowanceAsync(SqlConnection connection)
    {
        var counts = await connection.QuerySingleAsync<(int Pending, int Dead, int SentToday)>(
            """
            SELECT
              (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 0),
              (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 2),
              (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 1 AND ProcessedAt >= CAST(SYSUTCDATETIME() AS DATE));
            """);
        metrics.OutboxPending = counts.Pending;
        metrics.OutboxDead = counts.Dead;

        var cap = emailOptions.Value.DailyCap;
        if (counts.SentToday >= cap && counts.Pending > 0)
        {
            metrics.Outbox("capped");
            logger.LogWarning("Daily e-mail cap {Cap} reached; {Pending} messages wait until tomorrow", cap, counts.Pending);
        }
        return cap - counts.SentToday;
    }

    private async Task<List<QueuedMessage>> ClaimAsync(SqlConnection connection, int batch) =>
        (await connection.QueryAsync<QueuedMessage>(
            """
            WITH next AS (
              SELECT TOP (@batch) * FROM dbo.OutboxMessages WITH (ROWLOCK, UPDLOCK, READPAST)
              -- +1 ms: SYSUTCDATETIME() stored into DATETIME2(3) rounds UP by up to 0.5 ms, so a row scheduled
              -- "now" could look future-dated to an immediate poll (seen as a flaky test).
              WHERE Status = 0 AND NextAttemptAt <= DATEADD(MILLISECOND, 1, SYSUTCDATETIME())
                AND (LockedUntil IS NULL OR LockedUntil < SYSUTCDATETIME())
              -- Account mail (verify, reset) first: a burst of answers must not hold back a sign-up link behind the daily cap.
              ORDER BY CASE WHEN MessageType = @last THEN 1 ELSE 0 END, NextAttemptAt)
            UPDATE next SET LockedUntil = DATEADD(SECOND, @lease, SYSUTCDATETIME()), Attempts = Attempts + 1
            OUTPUT inserted.MessageID, inserted.MessageType, inserted.Payload, inserted.Attempts, inserted.DedupKey;
            """, new { batch, lease = outboxOptions.Value.LeaseSeconds, last = MessageTypes.SurveyConfirmation })).ToList();

    /// <summary>False when the mail server is considered down, so the rest of the batch need not be tried.</summary>
    private async Task<bool> DeliverAsync(SqlConnection connection, QueuedMessage message, CancellationToken ct)
    {
        try
        {
            var email = composer.Compose(message);
            await Pipeline.ExecuteAsync(async token => await sender.SendAsync(email, token), ct);
            await connection.ExecuteAsync(
                "UPDATE dbo.OutboxMessages SET Status = 1, ProcessedAt = SYSUTCDATETIME(), LockedUntil = NULL, LastError = NULL WHERE MessageID = @id",
                new { id = message.MessageID });
            metrics.Outbox("sent");
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await RecordFailureAsync(connection, message, ex);
            return ex is not BrokenCircuitException;
        }
    }

    private async Task RecordFailureAsync(SqlConnection connection, QueuedMessage message, Exception ex)
    {
        var o = outboxOptions.Value;
        var brokenCircuit = ex is BrokenCircuitException; // nothing was sent, so it does not count as an attempt
        var dead = !brokenCircuit && message.Attempts >= o.MaxAttempts;
        // Backoff: base * 2^(attempt-1), capped at 1h, with ±20% jitter.
        var backoff = Math.Min(3600, o.BaseBackoffSeconds * Math.Pow(2, message.Attempts - 1));
        var seconds = (int)(backoff * (0.8 + Random.Shared.NextDouble() * 0.4));
        await connection.ExecuteAsync(
            """
            UPDATE dbo.OutboxMessages
               SET Status = @status, LockedUntil = NULL, LastError = @error,
                   Attempts = CASE WHEN @brokenCircuit = 1 THEN Attempts - 1 ELSE Attempts END,
                   NextAttemptAt = DATEADD(SECOND, @seconds, SYSUTCDATETIME()),
                   ProcessedAt = CASE WHEN @status = 2 THEN SYSUTCDATETIME() ELSE NULL END
             WHERE MessageID = @id
            """,
            new { id = message.MessageID, status = dead ? 2 : 0, error = Pii.Scrub(ex.GetType().Name + ": " + ex.Message), seconds, brokenCircuit });
        metrics.Outbox(dead ? "dead" : "retry");
        if (dead)
            logger.LogError("Outbox message {MessageId} is dead after {Attempts} attempts: {Error}", message.MessageID, message.Attempts, Pii.Scrub(ex.Message));
        else
            logger.LogWarning("Outbox message {MessageId} attempt {Attempts} failed; retry in {Seconds}s", message.MessageID, message.Attempts, seconds);
    }
}
