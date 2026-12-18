using Dapper;
using Microsoft.Data.SqlClient;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Admin;

public sealed record ResponseRow(int ResponseID, string FullName, string Email, DateTime SubmissionDate,
                                 string Gender, string Age, string Country, string? Skills, int TotalCount);

public sealed record ResponseDetail(int ResponseID, string FullName, string Email, DateTime SubmissionDate, string Country, byte[] RowVer);

public sealed record DayCount(DateTime Day, int Count);

public sealed record DashboardStats(long Total, long Last7, long Previous7, string? TopCountry, long TopCountryCount,
                                    string? TopSkill, long TopSkillCount, IReadOnlyList<DayCount> Last14Days);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public enum UpdateOutcome { Updated, NotFound, Conflict, DuplicateEmail }

/// <summary>All admin queries. Every list query is one round trip (skills via STRING_AGG, total via COUNT(*) OVER).</summary>
public sealed class ResponsesRepository(Db db)
{
    public const int PageSize = 25;

    public async Task<PagedResult<ResponseRow>> ListAsync(string? search, int page, string culture, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        string? like = null;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            if (term.Length > 100) term = term[..100];
            like = "%" + InputRules.EscapeLike(InputRules.FoldForSearch(term)) + "%";
        }
        var ar = culture == "ar";
        var sql = $"""
            SELECT r.ResponseID, r.FullName, r.Email, r.SubmissionDate,
                   {(ar ? "g.GenderNameAr" : "g.GenderName")} AS Gender,
                   {(ar ? "a.AgeRangeAr" : "a.AgeRange")} AS Age,
                   {(ar ? "c.CountryNameAr" : "c.CountryName")} AS Country,
                   (SELECT STRING_AGG({(ar ? "s.SkillNameAr" : "s.SkillName")}, {(ar ? "N'، '" : "N', '")}) WITHIN GROUP (ORDER BY s.SortOrder)
                      FROM dbo.ResponseSkills rs JOIN dbo.Skills s ON s.SkillID = rs.SkillID
                     WHERE rs.ResponseID = r.ResponseID) AS Skills,
                   COUNT(*) OVER () AS TotalCount
              FROM dbo.SurveyResponses r
              JOIN dbo.Genders g   ON g.GenderID = r.GenderID
              JOIN dbo.Ages a      ON a.AgeID = r.AgeID
              JOIN dbo.Countries c ON c.CountryID = r.CountryID
             WHERE (@like IS NULL
                    OR r.FullNameSearch COLLATE Arabic_100_CI_AI LIKE @like ESCAPE '\'
                    OR r.EmailNormalized LIKE @like ESCAPE '\')
             ORDER BY r.SubmissionDate DESC, r.ResponseID DESC
             OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY;
            """;
        await using var c = await db.OpenAsync(ct);
        var p = new DynamicParameters();
        p.Add("like", like, System.Data.DbType.String, size: 210); // fixed size → one cached plan for every search term
        p.Add("skip", (page - 1) * PageSize);
        p.Add("take", PageSize);
        var rows = (await c.QueryAsync<ResponseRow>(new CommandDefinition(sql, p, cancellationToken: ct))).ToList();
        var total = rows.Count > 0 ? rows[0].TotalCount : 0;
        if (rows.Count == 0 && page > 1)
        {
            // Out-of-range page: report the real total so the UI can offer to go back.
            total = await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.SurveyResponses");
        }
        return new PagedResult<ResponseRow>(rows, total, page, PageSize);
    }

    public async Task<DashboardStats> StatsAsync(string culture, CancellationToken ct = default)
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
            """, cancellationToken: ct));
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
        return await c.ExecuteAsync("DELETE FROM dbo.SurveyResponses WHERE ResponseID = @id", new { id }) == 1;
    }

    /// <summary>Streams every response for CSV export without materialising the whole table.</summary>
    public async IAsyncEnumerable<ResponseRow> StreamAllAsync(string culture, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var ar = culture == "ar";
        await using var c = await db.OpenAsync(ct);
        var rows = c.QueryUnbufferedAsync<ResponseRow>($"""
            SELECT r.ResponseID, r.FullName, r.Email, r.SubmissionDate,
                   {(ar ? "g.GenderNameAr" : "g.GenderName")} AS Gender, {(ar ? "a.AgeRangeAr" : "a.AgeRange")} AS Age,
                   {(ar ? "c.CountryNameAr" : "c.CountryName")} AS Country,
                   (SELECT STRING_AGG({(ar ? "s.SkillNameAr" : "s.SkillName")}, N'; ') WITHIN GROUP (ORDER BY s.SortOrder)
                      FROM dbo.ResponseSkills rs JOIN dbo.Skills s ON s.SkillID = rs.SkillID WHERE rs.ResponseID = r.ResponseID) AS Skills,
                   0 AS TotalCount
              FROM dbo.SurveyResponses r
              JOIN dbo.Genders g ON g.GenderID = r.GenderID JOIN dbo.Ages a ON a.AgeID = r.AgeID JOIN dbo.Countries c ON c.CountryID = r.CountryID
             ORDER BY r.SubmissionDate DESC, r.ResponseID DESC
            """);
        await foreach (var row in rows.WithCancellation(ct)) yield return row;
    }
}
