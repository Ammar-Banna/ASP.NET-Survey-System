using Dapper;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Admin;

public sealed record DailyCount(DateTime Day, int SignUps, int Surveys, int Answers, int MailsSent, int Errors);

public sealed record ErrorGroup(string Fingerprint, int Occurrences, DateTime FirstSeen, DateTime LastSeen, string Category,
    string Message, string? Exception, string? TraceId, string? Operation, string? AppVersion);

/// <summary>
/// Aggregate daily counters and logged errors, computed from the app's own tables (D-14, D-20): no analytics
/// service, no per-person data. Counts what is still stored, so deleted accounts and purged mail drop out.
/// </summary>
public sealed class OpsReport(Db db)
{
    public const int Days = 14;

    public async Task<IReadOnlyList<DailyCount>> DailyAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition("""
            DECLARE @from DATE = DATEADD(DAY, 1 - @days, CAST(SYSUTCDATETIME() AS DATE));
            SELECT CAST(CreatedAt AS DATE) AS Day, COUNT(*) AS N FROM dbo.Accounts WHERE CreatedAt >= @from GROUP BY CAST(CreatedAt AS DATE);
            SELECT CAST(CreatedAt AS DATE) AS Day, COUNT(*) AS N FROM dbo.Surveys WHERE CreatedAt >= @from GROUP BY CAST(CreatedAt AS DATE);
            SELECT CAST(SubmittedAt AS DATE) AS Day, COUNT(*) AS N FROM dbo.FormResponses WHERE SubmittedAt >= @from GROUP BY CAST(SubmittedAt AS DATE);
            SELECT CAST(ProcessedAt AS DATE) AS Day, COUNT(*) AS N FROM dbo.OutboxMessages
             WHERE Status = 1 AND ProcessedAt >= @from GROUP BY CAST(ProcessedAt AS DATE);
            SELECT CAST(OccurredAt AS DATE) AS Day, COUNT(*) AS N FROM dbo.ErrorLog WHERE OccurredAt >= @from GROUP BY CAST(OccurredAt AS DATE);
            """, new { days = Days }, cancellationToken: ct));
        var series = new List<Dictionary<DateTime, int>>();
        for (var i = 0; i < 5; i++) series.Add((await grid.ReadAsync<(DateTime Day, int N)>()).ToDictionary(r => r.Day, r => r.N));
        var today = DateTime.UtcNow.Date;
        return Enumerable.Range(0, Days).Select(i => today.AddDays(-i)).Select(d => new DailyCount(d,
            series[0].GetValueOrDefault(d), series[1].GetValueOrDefault(d), series[2].GetValueOrDefault(d),
            series[3].GetValueOrDefault(d), series[4].GetValueOrDefault(d))).ToList();
    }

    public async Task<IReadOnlyList<ErrorGroup>> ErrorsAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        // One row per problem, newest first, showing its latest occurrence.
        return (await c.QueryAsync<ErrorGroup>(new CommandDefinition("""
            WITH g AS (
              SELECT Fingerprint, COUNT(*) AS Occurrences, MIN(OccurredAt) AS FirstSeen, MAX(ErrorID) AS LastId
                FROM dbo.ErrorLog GROUP BY Fingerprint)
            SELECT TOP 50 g.Fingerprint, g.Occurrences, g.FirstSeen, e.OccurredAt AS LastSeen, e.Category, e.Message, e.Exception,
                   e.TraceId, e.Operation, e.AppVersion
              FROM g JOIN dbo.ErrorLog e ON e.ErrorID = g.LastId
             ORDER BY e.OccurredAt DESC
            """, cancellationToken: ct))).ToList();
    }
}
