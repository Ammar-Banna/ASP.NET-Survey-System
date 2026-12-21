using Dapper;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

public sealed record PlatformStats(int Accounts, int VerifiedAccounts, int Surveys, int OpenSurveys, long Responses, int OpenReports);
public sealed record ReportRow(int ReportID, int SurveyID, string PublicId, string Title, byte Status, string Reason, string? Details, DateTime CreatedAt, string OwnerEmail);
public sealed record AccountRow(int AccountID, string Email, string DisplayName, bool Verified, bool IsDisabled, int Surveys, DateTime CreatedAt, DateTime? LastLoginAt);

/// <summary>Platform-admin moderation: abuse reports, survey takedown, account disable. No access to response content.</summary>
public sealed class PlatformAdmin(Db db)
{
    public async Task<PlatformStats> StatsAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleAsync<PlatformStats>("""
            SELECT (SELECT COUNT(*) FROM dbo.Accounts) AS Accounts,
                   (SELECT COUNT(*) FROM dbo.Accounts WHERE EmailVerifiedAt IS NOT NULL) AS VerifiedAccounts,
                   (SELECT COUNT(*) FROM dbo.Surveys WHERE DeletedAt IS NULL) AS Surveys,
                   (SELECT COUNT(*) FROM dbo.Surveys WHERE Status = 1 AND DeletedAt IS NULL) AS OpenSurveys,
                   (SELECT ISNULL(SUM(CAST(ResponseCount AS BIGINT)), 0) FROM dbo.Surveys) AS Responses,
                   (SELECT COUNT(*) FROM dbo.SurveyReports WHERE ResolvedAt IS NULL) AS OpenReports
            """);
    }

    public async Task<IReadOnlyList<ReportRow>> OpenReportsAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<ReportRow>("""
            SELECT TOP (100) r.ReportID, s.SurveyID, s.PublicId, s.Title, s.Status, r.Reason, r.Details, r.CreatedAt, a.Email AS OwnerEmail
              FROM dbo.SurveyReports r JOIN dbo.Surveys s ON s.SurveyID = r.SurveyID JOIN dbo.Accounts a ON a.AccountID = s.OwnerID
             WHERE r.ResolvedAt IS NULL ORDER BY r.CreatedAt DESC
            """)).ToList();
    }

    public async Task<bool> SetSuspendedAsync(int surveyId, bool suspended, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteAsync("""
            UPDATE dbo.Surveys SET Status = CASE WHEN @suspended = 1 THEN 3 WHEN PublishedVersion IS NULL THEN 0 ELSE 2 END, UpdatedAt = SYSUTCDATETIME()
             WHERE SurveyID = @surveyId;
            UPDATE dbo.SurveyReports SET ResolvedAt = SYSUTCDATETIME() WHERE SurveyID = @surveyId AND ResolvedAt IS NULL;
            """, new { surveyId, suspended }) > 0;
    }

    public async Task ResolveReportAsync(int reportId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("UPDATE dbo.SurveyReports SET ResolvedAt = SYSUTCDATETIME() WHERE ReportID = @reportId", new { reportId });
    }

    public async Task<IReadOnlyList<AccountRow>> FindAccountsAsync(string? query, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        var q = string.IsNullOrWhiteSpace(query) ? null : "%" + InputRules.EscapeLike(query.Trim().ToLowerInvariant()) + "%";
        return (await c.QueryAsync<AccountRow>("""
            SELECT TOP (50) a.AccountID, a.Email, a.DisplayName, CAST(CASE WHEN a.EmailVerifiedAt IS NULL THEN 0 ELSE 1 END AS BIT) AS Verified, a.IsDisabled,
                   (SELECT COUNT(*) FROM dbo.Surveys s WHERE s.OwnerID = a.AccountID AND s.DeletedAt IS NULL) AS Surveys, a.CreatedAt, a.LastLoginAt
              FROM dbo.Accounts a
             WHERE @q IS NULL OR a.EmailNormalized LIKE @q ESCAPE '\'
             ORDER BY a.CreatedAt DESC
            """, new { q })).ToList();
    }

    /// <summary>Disabling signs the account out everywhere (new stamp) and closes its open surveys.</summary>
    public async Task<bool> SetDisabledAsync(int accountId, bool disabled, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteAsync("""
            UPDATE dbo.Accounts SET IsDisabled = @disabled, SecurityStamp = NEWID() WHERE AccountID = @accountId;
            IF @disabled = 1 UPDATE dbo.Surveys SET Status = 3, UpdatedAt = SYSUTCDATETIME() WHERE OwnerID = @accountId AND Status IN (0, 1, 2);
            ELSE UPDATE dbo.Surveys SET Status = CASE WHEN PublishedVersion IS NULL THEN 0 ELSE 2 END WHERE OwnerID = @accountId AND Status = 3;
            """, new { accountId, disabled }) > 0;
    }
}
