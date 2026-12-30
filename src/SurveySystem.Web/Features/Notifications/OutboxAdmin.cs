using Dapper;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Notifications;

public sealed record OutboxRow(long MessageID, string MessageType, byte Status, int Attempts, DateTime NextAttemptAt,
                               string? LastError, DateTime CreatedAt, DateTime? ProcessedAt);

public sealed record OutboxSummary(int Pending, int SentToday, int Dead, IReadOnlyList<OutboxRow> Problems);

/// <summary>Dead-letter monitoring and manual re-drive.</summary>
public sealed class OutboxAdmin(Db db)
{
    public async Task<OutboxSummary> SummaryAsync()
    {
        await using var c = await db.OpenAsync();
        using var g = await c.QueryMultipleAsync("""
            SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 0;
            SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 1 AND ProcessedAt >= CAST(SYSUTCDATETIME() AS DATE);
            SELECT COUNT(*) FROM dbo.OutboxMessages WHERE Status = 2;
            SELECT TOP 50 MessageID, MessageType, Status, Attempts, NextAttemptAt, LastError, CreatedAt, ProcessedAt
              FROM dbo.OutboxMessages WHERE Status = 2 OR (Status = 0 AND Attempts > 0)
             ORDER BY Status DESC, CreatedAt DESC;
            """);
        return new OutboxSummary(await g.ReadSingleAsync<int>(), await g.ReadSingleAsync<int>(), await g.ReadSingleAsync<int>(),
            (await g.ReadAsync<OutboxRow>()).ToList());
    }

    public async Task<int> RetryDeadAsync(long? messageId)
    {
        await using var c = await db.OpenAsync();
        return await c.ExecuteAsync("""
            UPDATE dbo.OutboxMessages SET Status = 0, Attempts = 0, NextAttemptAt = SYSUTCDATETIME(), LockedUntil = NULL, ProcessedAt = NULL
             WHERE Status = 2 AND (@messageId IS NULL OR MessageID = @messageId)
            """, new { messageId });
    }
}
