using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Survey;

public sealed record LookupItem(int Id, string NameEn, string NameAr, bool Flag = false)
{
    public string Name(string culture) => culture == "ar" ? NameAr : NameEn;
}

public sealed record Lookups(IReadOnlyList<LookupItem> Ages, IReadOnlyList<LookupItem> Genders,
                             IReadOnlyList<LookupItem> Countries, IReadOnlyList<LookupItem> Skills);

/// <summary>
/// Read-mostly reference data (ages, genders, countries, skills).
/// Cache: in-process LRU-free MemoryCache (4 tiny entries, no eviction pressure), key "lookups:v1",
/// TTL = configured ± 10% jitter so instances don't expire together, single-flight refresh
/// (one DB query per instance on expiry, concurrent callers wait), hit/miss metered.
/// Consistency: eventual (≤ TTL) — acceptable because lookups change only by migration.
/// </summary>
public sealed class LookupService(Db db, IMemoryCache cache, IOptions<CachingOptions> options, AppMetrics metrics)
{
    private const string Key = "lookups:v1";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<Lookups> GetAsync(CancellationToken ct = default)
    {
        if (!options.Value.Enabled) return await LoadAsync(ct);

        if (cache.TryGetValue(Key, out Lookups? cached) && cached is not null)
        {
            metrics.Cache("lookups", hit: true);
            return cached;
        }

        await Gate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(Key, out cached) && cached is not null)
            {
                metrics.Cache("lookups", hit: true);
                return cached;
            }
            metrics.Cache("lookups", hit: false);
            var fresh = await LoadAsync(ct);
            var ttl = options.Value.LookupTtlSeconds;
            var jitter = Random.Shared.Next(-ttl / 10, ttl / 10 + 1);
            cache.Set(Key, fresh, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(Math.Max(5, ttl + jitter)),
                Size = 1,
            });
            return fresh;
        }
        finally
        {
            Gate.Release();
        }
    }

    public void Invalidate() => cache.Remove(Key);

    private async Task<Lookups> LoadAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        using var grid = await connection.QueryMultipleAsync(new CommandDefinition("""
            SELECT AgeID AS Id, AgeRange AS NameEn, AgeRangeAr AS NameAr, IsMinor AS Flag FROM dbo.Ages ORDER BY SortOrder;
            SELECT GenderID AS Id, GenderName AS NameEn, GenderNameAr AS NameAr, CAST(0 AS BIT) AS Flag FROM dbo.Genders ORDER BY SortOrder;
            SELECT CountryID AS Id, CountryName AS NameEn, CountryNameAr AS NameAr, CAST(0 AS BIT) AS Flag FROM dbo.Countries ORDER BY SortOrder;
            SELECT SkillID AS Id, SkillName AS NameEn, SkillNameAr AS NameAr, CAST(0 AS BIT) AS Flag FROM dbo.Skills ORDER BY SortOrder;
            """, cancellationToken: ct));
        return new Lookups(
            (await grid.ReadAsync<LookupItem>()).ToList(),
            (await grid.ReadAsync<LookupItem>()).ToList(),
            (await grid.ReadAsync<LookupItem>()).ToList(),
            (await grid.ReadAsync<LookupItem>()).ToList());
    }
}
