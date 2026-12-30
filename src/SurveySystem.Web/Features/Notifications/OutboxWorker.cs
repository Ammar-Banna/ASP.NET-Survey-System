using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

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
    Loc loc,
    IOptions<OutboxOptions> outboxOptions,
    IOptions<EmailOptions> emailOptions,
    IOptions<SurveyOptions> surveyOptions,
    AppMetrics metrics,
    IDataProtectionProvider dataProtection,
    ILogger<OutboxWorker> logger) : BackgroundService
{
    private readonly IDataProtector _accountLinks = dataProtection.CreateProtector("SurveySystem.Account.MailLink.v1");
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

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var o = outboxOptions.Value;
        await using var connection = await db.OpenAsync(ct);

        var counts = await connection.QuerySingleAsync<(int Pending, int Dead, int SentToday)>(
            """
            SELECT
              (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 0),
              (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 2),
              (SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 1 AND ProcessedAt >= CAST(SYSUTCDATETIME() AS DATE));
            """);
        metrics.OutboxPending = counts.Pending;
        metrics.OutboxDead = counts.Dead;

        if (counts.SentToday >= emailOptions.Value.DailyCap)
        {
            if (counts.Pending > 0)
            {
                metrics.Outbox("capped");
                logger.LogWarning("Daily e-mail cap {Cap} reached; {Pending} messages wait until tomorrow", emailOptions.Value.DailyCap, counts.Pending);
            }
            return 0;
        }
        if (_breakerState.CircuitState is CircuitState.Open or CircuitState.Isolated) return 0;

        var batch = Math.Min(o.BatchSize, emailOptions.Value.DailyCap - counts.SentToday);
        var claimed = (await connection.QueryAsync<ClaimedMessage>(
            """
            WITH next AS (
              SELECT TOP (@batch) * FROM dbo.OutboxMessages WITH (ROWLOCK, UPDLOCK, READPAST)
              -- +1 ms: SYSUTCDATETIME() stored into DATETIME2(3) rounds UP by up to 0.5 ms, so a row scheduled
              -- "now" could look future-dated to an immediate poll (seen as a flaky test).
              WHERE Status = 0 AND NextAttemptAt <= DATEADD(MILLISECOND, 1, SYSUTCDATETIME())
                AND (LockedUntil IS NULL OR LockedUntil < SYSUTCDATETIME())
              -- Account mail (verify, reset) first: a burst of answers must not hold back a sign-up link behind the daily cap.
              ORDER BY CASE WHEN MessageType = 'survey-confirmation' THEN 1 ELSE 0 END, NextAttemptAt)
            UPDATE next SET LockedUntil = DATEADD(SECOND, @lease, SYSUTCDATETIME()), Attempts = Attempts + 1
            OUTPUT inserted.MessageID, inserted.MessageType, inserted.Payload, inserted.Attempts, inserted.DedupKey;
            """, new { batch, lease = o.LeaseSeconds })).ToList();

        // Another instance may pick up a message once its lease ends. So a slow mail server must not keep us sending that long:
        // whatever cannot start in time goes back untouched.
        var startBefore = o.LeaseSeconds - SendTimeoutSeconds;
        var elapsed = Stopwatch.StartNew();
        foreach (var message in claimed)
        {
            if (message != claimed[0] && elapsed.Elapsed.TotalSeconds > startBefore)
            {
                await connection.ExecuteAsync(
                    "UPDATE dbo.OutboxMessages SET LockedUntil = NULL, Attempts = Attempts - 1 WHERE MessageID IN @ids AND Status = 0",
                    new { ids = claimed.SkipWhile(m => m != message).Select(m => m.MessageID).ToArray() });
                break;
            }
            try
            {
                var email = Compose(message);
                await Pipeline.ExecuteAsync(async token => await sender.SendAsync(email, token), ct);
                await connection.ExecuteAsync(
                    "UPDATE dbo.OutboxMessages SET Status = 1, ProcessedAt = SYSUTCDATETIME(), LockedUntil = NULL, LastError = NULL WHERE MessageID = @id",
                    new { id = message.MessageID });
                metrics.Outbox("sent");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var brokenCircuit = ex is BrokenCircuitException;
                var dead = !brokenCircuit && message.Attempts >= o.MaxAttempts;
                // Backoff: base * 2^(attempt-1) with ±20% jitter, capped at 1h.
                var seconds = Math.Min(3600, o.BaseBackoffSeconds * Math.Pow(2, message.Attempts - 1));
                seconds *= 0.8 + Random.Shared.NextDouble() * 0.4;
                await connection.ExecuteAsync(
                    """
                    UPDATE dbo.OutboxMessages
                       SET Status = @status, LockedUntil = NULL, LastError = @error,
                           Attempts = CASE WHEN @brokenCircuit = 1 THEN Attempts - 1 ELSE Attempts END,
                           NextAttemptAt = DATEADD(SECOND, @seconds, SYSUTCDATETIME()),
                           ProcessedAt = CASE WHEN @status = 2 THEN SYSUTCDATETIME() ELSE NULL END
                     WHERE MessageID = @id
                    """,
                    new { id = message.MessageID, status = dead ? 2 : 0, error = Pii.Scrub(ex.GetType().Name + ": " + ex.Message), seconds = (int)seconds, brokenCircuit });
                metrics.Outbox(dead ? "dead" : "retry");
                if (dead) logger.LogError("Outbox message {MessageId} is dead after {Attempts} attempts: {Error}", message.MessageID, message.Attempts, Pii.Scrub(ex.Message));
                else logger.LogWarning("Outbox message {MessageId} attempt {Attempts} failed; retry in {Seconds}s", message.MessageID, message.Attempts, (int)seconds);
                if (brokenCircuit) break;
            }
        }
        return claimed.Count;
    }

    private OutgoingEmail Compose(ClaimedMessage message)
    {
        var e = emailOptions.Value;
        var domain = e.FromAddress.Contains('@') ? e.FromAddress[(e.FromAddress.IndexOf('@') + 1)..] : "localhost";
        var messageId = $"{message.DedupKey.Replace(':', '-')}@{domain}";
        var signature = $"{e.FromName}" + (string.IsNullOrWhiteSpace(e.SenderPostalAddress) ? "" : "\n" + e.SenderPostalAddress);
        var baseUrl = surveyOptions.Value.PublicBaseUrl.TrimEnd('/');

        if (message.MessageType is "account-verify" or "account-exists" or "password-reset")
        {
            var account = JsonSerializer.Deserialize<AccountEmail>(message.Payload)!;
            var ac = account.Culture == "ar" ? "ar" : "en";
            var (subjectKey, bodyKey, footerKey) = message.MessageType switch
            {
                "account-verify" => ("Email.Verify.Subject", "Email.Verify.Body", "Email.Verify.Footer"),
                "account-exists" => ("Email.Exists.Subject", "Email.Exists.Body", "Email.Exists.Footer"),
                _ => ("Email.Reset.Subject", "Email.Reset.Body", "Email.Reset.Footer"),
            };
            // The link was encrypted when queued; only the app (not a database reader) can turn it back into a usable URL.
            var link = baseUrl + _accountLinks.Unprotect(account.ProtectedLink);
            var text = string.Join("\n\n",
                account.Name.Length == 0 ? loc.Get(ac, "Email.Greeting") : loc.Get(ac, "Email.Hello").Replace("{0}", account.Name, StringComparison.Ordinal),
                loc.Get(ac, bodyKey),
                link,
                loc.Get(ac, footerKey),
                signature);
            return new OutgoingEmail(account.To, loc.Get(ac, subjectKey), text, messageId);
        }

        if (message.MessageType == "admin-alert")
        {
            // Admin-only and English: it reports a problem, not a user's data (messages are scrubbed when logged).
            var alert = JsonSerializer.Deserialize<AlertEmail>(message.Payload)!;
            return new OutgoingEmail(alert.To, $"[{e.FromName}] {alert.Subject}",
                $"{alert.Body}\n\n{baseUrl}/Admin/Health\n\nAt most one alert per problem per day is sent.", messageId);
        }

        if (message.MessageType != "survey-confirmation")
            throw new InvalidOperationException($"Unknown outbox message type '{message.MessageType}'.");
        var payload = JsonSerializer.Deserialize<ConfirmationEmail>(message.Payload)!;
        var c = payload.Culture == "ar" ? "ar" : "en";
        var body = string.Join("\n\n",
            // No name: anyone can type any address, and their text must not reach a stranger's inbox.
            loc.Get(c, "Email.Greeting"),
            loc.Get(c, "Email.Body"),
            loc.Get(c, "Email.WhyReceived"),
            loc.Get(c, "Email.Privacy").Replace("{0}", baseUrl + "/Privacy", StringComparison.Ordinal),
            signature);
        return new OutgoingEmail(payload.To, loc.Get(c, "Email.Subject"), body, messageId);
    }

    private sealed record ClaimedMessage(long MessageID, string MessageType, string Payload, int Attempts, string DedupKey);
}
