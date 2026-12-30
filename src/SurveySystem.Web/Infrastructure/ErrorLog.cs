using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Dapper;
using SurveySystem.Web.Features.Notifications;

namespace SurveySystem.Web.Infrastructure;

public sealed record ErrorEntry(DateTime OccurredAt, string Fingerprint, string Category, string Message, string? Exception,
    string? TraceId, string? Operation, string AppVersion);

/// <summary>
/// In-memory hand-off between the logger (which must never block or touch the database) and <see cref="ErrorLogWorker"/>.
/// Bounded: during an error storm the oldest unsaved entries are dropped rather than growing memory on a 256 MB host.
/// </summary>
public sealed class ErrorLogSink
{
    private readonly Channel<ErrorEntry> _channel = Channel.CreateBounded<ErrorEntry>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public void Add(ErrorEntry entry) => _channel.Writer.TryWrite(entry);

    public List<ErrorEntry> Drain(int max)
    {
        var list = new List<ErrorEntry>();
        while (list.Count < max && _channel.Reader.TryRead(out var e)) list.Add(e);
        return list;
    }

    public ValueTask<bool> WaitAsync(CancellationToken ct) => _channel.Reader.WaitToReadAsync(ct);
}

public sealed class DbErrorLoggerProvider(ErrorLogSink sink) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new DbErrorLogger(categoryName, sink);
    public void Dispose() { }

    private sealed class DbErrorLogger(string category, ErrorLogSink sink) : ILogger
    {
        // The worker's own failures (database down) must not feed back into the sink.
        private readonly bool _ignored = category.StartsWith(typeof(ErrorLogWorker).FullName!, StringComparison.Ordinal);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error && !_ignored;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var template = state is IReadOnlyList<KeyValuePair<string, object?>> kv
                ? kv.FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string : null;
            var activity = Activity.Current;
            sink.Add(new ErrorEntry(
                DateTime.UtcNow,
                ErrorLog.Fingerprint(category, exception?.GetType().FullName, template ?? formatter(state, exception)),
                Truncate(category, 200),
                Pii.Scrub(formatter(state, exception), 1000),
                exception is null ? null : ErrorLog.Describe(exception),
                activity?.TraceId.ToString(),
                activity is null ? null : Truncate(activity.DisplayName, 200),
                AppVersion.Value));
        }
    }

    private static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;
}

public static class ErrorLog
{
    /// <summary>Same place, same exception type, same message template → same problem, whatever the values were.</summary>
    public static string Fingerprint(string category, string? exceptionType, string template) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{category}|{exceptionType}|{template}")))[..16];

    /// <summary>Type, scrubbed message and the first stack frames: enough to find the line, without personal data.</summary>
    public static string Describe(Exception ex)
    {
        var sb = new StringBuilder();
        for (var e = ex; e is not null && sb.Length < 1800; e = e.InnerException)
        {
            if (sb.Length > 0) sb.Append("\n---> ");
            sb.Append(e.GetType().FullName).Append(": ").Append(Pii.Scrub(e.Message, 400));
            foreach (var line in (e.StackTrace ?? "").Split('\n').Take(6)) sb.Append('\n').Append(line.TrimEnd());
        }
        return sb.Length > 2000 ? sb.ToString(0, 2000) : sb.ToString();
    }
}

/// <summary>Writes logged errors to dbo.ErrorLog in batches and alerts the admin once per new problem per day.</summary>
public sealed class ErrorLogWorker(ErrorLogSink sink, Db db, AdminAlerts alerts, ILogger<ErrorLogWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await sink.WaitAsync(stoppingToken);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);   // gather a burst into one batch
                await FlushAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not save logged errors; trying again");
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    public async Task<int> FlushAsync(CancellationToken ct)
    {
        var batch = sink.Drain(200);
        if (batch.Count == 0) return 0;
        try
        {
            await using var c = await db.OpenAsync(ct);
            await c.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ErrorLog (OccurredAt, Fingerprint, Category, Message, Exception, TraceId, Operation, AppVersion)
                VALUES (@OccurredAt, @Fingerprint, @Category, @Message, @Exception, @TraceId, @Operation, @AppVersion)
                """, batch, cancellationToken: ct));
        }
        catch
        {
            foreach (var entry in batch) sink.Add(entry); // errors during a database outage are the ones worth reading afterwards
            throw;
        }
        foreach (var first in batch.GroupBy(e => e.Fingerprint).Select(g => g.First()))
            await alerts.RaiseAsync($"error:{first.Fingerprint}", $"Error: {first.Category}",
                $"{first.Message}\n\nTrace: {first.TraceId}\nVersion: {first.AppVersion}", ct);
        return batch.Count;
    }
}
