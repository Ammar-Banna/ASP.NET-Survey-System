using Dapper;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Admin;

public sealed record AuditEvent(long EventID, DateTime OccurredAt, string? UserName, string Action, int? TargetID, string? Detail);

/// <summary>Who did what in the admin area. Never stores respondent PII.</summary>
public sealed class AuditLog(Db db, ILogger<AuditLog> logger)
{
    public async Task WriteAsync(string? userName, string action, int? targetId = null, string? detail = null)
    {
        try
        {
            await using var c = await db.OpenAsync();
            await c.ExecuteAsync("INSERT INTO dbo.AuditEvents (UserName, Action, TargetID, Detail) VALUES (@userName, @action, @targetId, @detail)",
                new { userName, action, targetId, detail });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Audit write failed for {Action}", action);
        }
    }

    public async Task<IReadOnlyList<AuditEvent>> RecentAsync(int take = 50)
    {
        await using var c = await db.OpenAsync();
        return (await c.QueryAsync<AuditEvent>("""
            SELECT TOP (@take) EventID, OccurredAt, UserName, Action, TargetID, Detail
              FROM dbo.AuditEvents ORDER BY OccurredAt DESC, EventID DESC
            """, new { take })).ToList();
    }
}
