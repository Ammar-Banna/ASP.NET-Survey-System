using System.Runtime.CompilerServices;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Admin;

public sealed record ResponseRow(int ResponseID, string FullName, string Email, DateTime SubmissionDate,
                                 string Gender, string Age, string Country, string? Skills);

public sealed record ResponseDetail(int ResponseID, string FullName, string Email, DateTime SubmissionDate, string Country, byte[] RowVer);

public sealed record DayCount(DateTime Day, int Count);

public sealed record DashboardStats(long Total, long Last7, long Previous7, string? TopCountry, long TopCountryCount,
                                    string? TopSkill, long TopSkillCount, IReadOnlyList<DayCount> Last14Days);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public enum UpdateOutcome { Updated, NotFound, Conflict, DuplicateEmail }

/// <summary>
/// All admin queries. List = page keys from a narrow ordered index first, then lookups + skills for those 25 rows only
/// (load testing at 131k rows showed COUNT(*) OVER + per-row STRING_AGG cost 0.4–1.2 s of SQL CPU per request).
/// Dashboard stats are cached briefly per culture (eventually consistent by design: ≤ StatsTtlSeconds old).
/// </summary>
public sealed class ResponsesRepository(Db db, IMemoryCache cache, IOptions<CachingOptions> caching, AppMetrics metrics)
{
    public const int PageSize = 25;
    private const int AdminCommandTimeoutSeconds = 10; // fail fast instead of holding pooled connections for 30 s
    private readonly SemaphoreSlim _statsGate = new(1, 1);

    public async Task<PagedResult<ResponseRow>> ListAsync(string? search, int page, string culture, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        string? like = null;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            if (term.Length > 100) term = term[..100];
            like = "%" + InputRules.EscapeLike(InputRules.SearchKey(term)) + "%";
        }
        var ar = culture == "ar";
        // Two fixed query shapes (no "@like IS NULL OR ..." catch-all) so each gets its own good, cached plan.
        var filter = like is null ? "" : """
             WHERE r.SearchKey LIKE @like ESCAPE '\'
                OR r.EmailNormalized COLLATE Latin1_General_100_BIN2 LIKE @like ESCAPE '\'
            """;
        var sql = $"""
            WITH page AS (
                SELECT r.ResponseID, r.SubmissionDate
                  FROM dbo.SurveyResponses r
                {filter}
                 ORDER BY r.SubmissionDate DESC, r.ResponseID DESC
                 OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY)
            SELECT r.ResponseID, r.FullName, r.Email, r.SubmissionDate,
                   {(ar ? "g.GenderNameAr" : "g.GenderName")} AS Gender,
                   {(ar ? "a.AgeRangeAr" : "a.AgeRange")} AS Age,
                   {(ar ? "c.CountryNameAr" : "c.CountryName")} AS Country,
                   (SELECT STRING_AGG({(ar ? "s.SkillNameAr" : "s.SkillName")}, {(ar ? "N'، '" : "N', '")}) WITHIN GROUP (ORDER BY s.SortOrder)
                      FROM dbo.ResponseSkills rs JOIN dbo.Skills s ON s.SkillID = rs.SkillID
                     WHERE rs.ResponseID = r.ResponseID) AS Skills
              FROM page p
              JOIN dbo.SurveyResponses r ON r.ResponseID = p.ResponseID
              JOIN dbo.Genders g   ON g.GenderID = r.GenderID
              JOIN dbo.Ages a      ON a.AgeID = r.AgeID
              JOIN dbo.Countries c ON c.CountryID = r.CountryID
             ORDER BY p.SubmissionDate DESC, p.ResponseID DESC;
            """;
        await using var c = await db.OpenAsync(ct);
        var p = new DynamicParameters();
        if (like is not null) p.Add("like", like, System.Data.DbType.String, size: 210); // fixed size → one cached plan for every term
        p.Add("skip", (page - 1) * PageSize);
        p.Add("take", PageSize);
        var rows = (await c.QueryAsync<ResponseRow>(new CommandDefinition(sql, p, commandTimeout: AdminCommandTimeoutSeconds, cancellationToken: ct))).ToList();
        // A short first page is the whole result: skip the counting scan (most searches are selective).
        var total = page == 1 && rows.Count < PageSize
            ? rows.Count
            : await c.ExecuteScalarAsync<int>(new CommandDefinition(
                $"SELECT COUNT(*) FROM dbo.SurveyResponses r {filter};", p, commandTimeout: AdminCommandTimeoutSeconds, cancellationToken: ct));
        return new PagedResult<ResponseRow>(rows, total, page, PageSize);
    }

    public async Task<DashboardStats> StatsAsync(string culture, CancellationToken ct = default)
    {
        var options = caching.Value;
        if (!options.Enabled || options.StatsTtlSeconds <= 0) return await QueryStatsAsync(culture, ct);
        var key = "admin-stats:v1:" + culture;
        if (cache.TryGetValue(key, out DashboardStats? hit) && hit is not null) { metrics.Cache("admin-stats", true); return hit; }
        await _statsGate.WaitAsync(ct); // single-flight: one refresh per instance, not one per concurrent admin
        try
        {
            if (cache.TryGetValue(key, out hit) && hit is not null) { metrics.Cache("admin-stats", true); return hit; }
            metrics.Cache("admin-stats", false);
            var fresh = await QueryStatsAsync(culture, ct);
            cache.Set(key, fresh, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(options.StatsTtlSeconds), Size = 1 });
            return fresh;
        }
        finally { _statsGate.Release(); }
    }

    /// <summary>Edits/deletes made here show up immediately on this instance; other instances within StatsTtlSeconds.</summary>
    private void InvalidateStats()
    {
        cache.Remove("admin-stats:v1:en");
        cache.Remove("admin-stats:v1:ar");
    }

    private async Task<DashboardStats> QueryStatsAsync(string culture, CancellationToken ct)
    {
        var ar = culture == "ar";
        await using var c = await db.OpenAsync(ct);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition($"""
            DECLARE @now DATETIME2(0) = SYSUTCDATETIME();
            DECLARE @today DATE = CAST(@now AS DATE);
            SELECT COUNT_BIG(*) FROM dbo.SurveyResponses;
            SELECT COUNT_BIG(*) FROM dbo.SurveyResponses WHERE SubmissionDate >= DATEADD(DAY, -7, @now);
            SELECT COUNT_BIG(*) FROM dbo.SurveyResponses WHERE SubmissionDate >= DATEADD(DAY, -14, @now) AND SubmissionDate < DATEADD(DAY, -7, @now);
            SELECT TOP 1 {(ar ? "c.CountryNameAr" : "c.CountryName")} AS Name, COUNT_BIG(*) AS N
              FROM dbo.SurveyResponses r JOIN dbo.Countries c ON c.CountryID = r.CountryID
             GROUP BY c.CountryID, {(ar ? "c.CountryNameAr" : "c.CountryName")} ORDER BY N DESC, c.CountryID;
            SELECT TOP 1 {(ar ? "s.SkillNameAr" : "s.SkillName")} AS Name, COUNT_BIG(*) AS N
              FROM dbo.ResponseSkills rs JOIN dbo.Skills s ON s.SkillID = rs.SkillID
             GROUP BY s.SkillID, {(ar ? "s.SkillNameAr" : "s.SkillName")} ORDER BY N DESC, s.SkillID;
            SELECT CAST(SubmissionDate AS DATE) AS Day, COUNT(*) AS Count
              FROM dbo.SurveyResponses WHERE SubmissionDate >= DATEADD(DAY, -13, @today)
             GROUP BY CAST(SubmissionDate AS DATE);
            """, commandTimeout: AdminCommandTimeoutSeconds, cancellationToken: ct));
        var total = await grid.ReadSingleAsync<long>();
        var last7 = await grid.ReadSingleAsync<long>();
        var prev7 = await grid.ReadSingleAsync<long>();
        var topCountry = await grid.ReadSingleOrDefaultAsync<(string Name, long N)?>();
        var topSkill = await grid.ReadSingleOrDefaultAsync<(string Name, long N)?>();
        var days = (await grid.ReadAsync<DayCount>()).ToDictionary(d => d.Day.Date, d => d.Count);
        var today = DateTime.UtcNow.Date;
        var series = Enumerable.Range(0, 14).Select(i => today.AddDays(i - 13))
            .Select(d => new DayCount(d, days.GetValueOrDefault(d))).ToList();
        return new DashboardStats(total, last7, prev7, topCountry?.Name, topCountry?.N ?? 0, topSkill?.Name, topSkill?.N ?? 0, series);
    }

    public async Task<ResponseDetail?> GetAsync(int id, string culture, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<ResponseDetail>($"""
            SELECT r.ResponseID, r.FullName, r.Email, r.SubmissionDate, {(culture == "ar" ? "c.CountryNameAr" : "c.CountryName")} AS Country, r.RowVer
              FROM dbo.SurveyResponses r JOIN dbo.Countries c ON c.CountryID = r.CountryID WHERE r.ResponseID = @id
            """, new { id });
    }

    /// <summary>Optimistic concurrency: the update only applies if nobody changed the row since it was loaded.</summary>
    public async Task<UpdateOutcome> UpdateAsync(int id, string fullName, string email, byte[] rowVersion, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        try
        {
            var rows = await c.ExecuteAsync("""
                UPDATE dbo.SurveyResponses SET FullName = @fullName, Email = @email, EmailNormalized = @key, UpdatedAt = SYSUTCDATETIME()
                 WHERE ResponseID = @id AND RowVer = @rowVersion
                """, new { id, fullName, email, key = InputRules.EmailKey(email), rowVersion });
            if (rows == 1) return UpdateOutcome.Updated;
            var exists = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SurveyResponses WHERE ResponseID = @id", new { id });
            return exists == 0 ? UpdateOutcome.NotFound : UpdateOutcome.Conflict;
        }
        catch (SqlException ex) when (Db.IsUniqueViolation(ex, out _))
        {
            return UpdateOutcome.DuplicateEmail;
        }
    }

    /// <summary>Single statement; skills go with it via ON DELETE CASCADE (atomic, no half-deleted rows).</summary>
    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        var deleted = await c.ExecuteAsync("DELETE FROM dbo.SurveyResponses WHERE ResponseID = @id", new { id }) == 1;
        if (deleted) InvalidateStats();
        return deleted;
    }

    /// <summary>Streams every response for CSV export without materialising the whole table.</summary>
    public async IAsyncEnumerable<ResponseRow> StreamAllAsync(string culture, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var ar = culture == "ar";
        await using var c = await db.OpenAsync(ct);
        var rows = c.QueryUnbufferedAsync<ResponseRow>($"""
            SELECT r.ResponseID, r.FullName, r.Email, r.SubmissionDate,
                   {(ar ? "g.GenderNameAr" : "g.GenderName")} AS Gender, {(ar ? "a.AgeRangeAr" : "a.AgeRange")} AS Age,
                   {(ar ? "c.CountryNameAr" : "c.CountryName")} AS Country,
                   (SELECT STRING_AGG({(ar ? "s.SkillNameAr" : "s.SkillName")}, N'; ') WITHIN GROUP (ORDER BY s.SortOrder)
                      FROM dbo.ResponseSkills rs JOIN dbo.Skills s ON s.SkillID = rs.SkillID WHERE rs.ResponseID = r.ResponseID) AS Skills
              FROM dbo.SurveyResponses r
              JOIN dbo.Genders g ON g.GenderID = r.GenderID JOIN dbo.Ages a ON a.AgeID = r.AgeID JOIN dbo.Countries c ON c.CountryID = r.CountryID
             ORDER BY r.SubmissionDate DESC, r.ResponseID DESC
            """);
        await foreach (var row in rows.WithCancellation(ct)) yield return row;
    }
}
