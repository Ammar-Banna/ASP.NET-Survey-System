using Dapper;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Notifications;

namespace SurveySystem.Web.Infrastructure;

public enum StorageLevel { Ok, Warn, Full }

public sealed record StorageStatus(StorageLevel Level, long UsedBytes, long LimitBytes)
{
    public int Percent => LimitBytes <= 0 ? 0 : (int)Math.Min(100, UsedBytes * 100 / LimitBytes);
    public static readonly StorageStatus Unlimited = new(StorageLevel.Ok, 0, 0);
}

/// <summary>
/// Watches how full the database is against the host's size limit (MonsterASP free: 1 GB). When it is nearly
/// full, new surveys and new answers are refused so that everything else (sign-in, results, exports, deleting
/// to make room) keeps working instead of every write failing at once. Checked at most every few minutes.
/// </summary>
public sealed class StorageGuard(Db db, IOptions<PlatformOptions> options, TimeProvider time, AppMetrics metrics, AdminAlerts alerts, ILogger<StorageGuard> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private StorageStatus _status = StorageStatus.Unlimited;
    private DateTimeOffset _checkedAt = DateTimeOffset.MinValue;

    public StorageStatus Last => _status;

    public static StorageLevel LevelFor(long used, long limit, int warnPercent, int fullPercent)
    {
        if (limit <= 0) return StorageLevel.Ok;
        var percent = used * 100.0 / limit;
        return percent >= fullPercent ? StorageLevel.Full : percent >= warnPercent ? StorageLevel.Warn : StorageLevel.Ok;
    }

    public async ValueTask<StorageStatus> GetAsync(CancellationToken ct = default)
    {
        var o = options.Value;
        if (o.StorageLimitMb <= 0) return StorageStatus.Unlimited;
        if (time.GetUtcNow() - _checkedAt < TimeSpan.FromSeconds(o.StorageCheckSeconds)) return _status;
        await _gate.WaitAsync(ct);
        try
        {
            if (time.GetUtcNow() - _checkedAt < TimeSpan.FromSeconds(o.StorageCheckSeconds)) return _status;
            var limit = o.StorageLimitMb * 1024L * 1024L;
            long used;
            try
            {
                await using var c = await db.OpenAsync(ct);
                // Pages in use in the data files; free space inside the files does not count.
                used = await c.ExecuteScalarAsync<long>(new CommandDefinition(
                    "SELECT ISNULL(SUM(CAST(FILEPROPERTY(name, 'SpaceUsed') AS BIGINT)), 0) * 8192 FROM sys.database_files WHERE type = 0",
                    cancellationToken: ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Measuring must never take the site down; keep the last answer and try again next time.
                logger.LogWarning(ex, "Could not measure database size");
                _checkedAt = time.GetUtcNow();
                return _status;
            }
            metrics.DatabaseUsedBytes = used;
            var previous = _status.Level;
            _status = new StorageStatus(LevelFor(used, limit, o.StorageWarnPercent, o.StorageFullPercent), used, limit);
            _checkedAt = time.GetUtcNow();
            if (_status.Level != previous && _status.Level != StorageLevel.Ok)
            {
                logger.LogWarning("Database is {Percent}% full ({UsedMb} of {LimitMb} MB): level {Level}",
                    _status.Percent, used / (1024 * 1024), o.StorageLimitMb, _status.Level);
                await alerts.RaiseAsync($"storage:{_status.Level}", $"Database {_status.Percent}% full",
                    _status.Level == StorageLevel.Full
                        ? $"The database uses {used / (1024 * 1024)} of {o.StorageLimitMb} MB. " +
                          "New surveys and new answers are refused until space is freed. See docs/OPERATIONS.md, \"Database nearly full\"."
                        : $"The database uses {used / (1024 * 1024)} of {o.StorageLimitMb} MB. " +
                          $"At {o.StorageFullPercent}% new surveys and answers will be refused. See docs/OPERATIONS.md, \"Database nearly full\".",
                    ct);
            }
            return _status;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<bool> IsFullAsync(CancellationToken ct = default) => (await GetAsync(ct)).Level == StorageLevel.Full;
}
