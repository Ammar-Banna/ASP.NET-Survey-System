namespace SurveySystem.Web.Features.Forms;

public static class SurveyStatus
{
    public const byte Draft = 0, Open = 1, Closed = 2, Suspended = 3;
}

public sealed record SurveyRecord(int SurveyID, string PublicId, int OwnerID, string Title, byte Status, string DraftJson, int? PublishedVersion,
                                  int ResponseCount, int? MaxResponses, DateTime? CloseAt, bool PublicResults, DateTime CreatedAt, DateTime UpdatedAt,
                                  DateTime? LastResponseAt, byte[] RowVer)
{
    /// <summary>Accepting answers right now (open, before the close date, under the response cap).</summary>
    public bool AcceptsResponses(int platformMax) =>
        Status == SurveyStatus.Open && PublishedVersion is not null &&
        (CloseAt is null || CloseAt > DateTime.UtcNow) &&
        (MaxResponses is null || ResponseCount < MaxResponses) && ResponseCount < platformMax;

    public string Revision => Convert.ToBase64String(RowVer);
}

public enum SaveOutcome { Saved, NotFound, Conflict, Invalid }

public enum RestoreOutcome { Restored, NotFound, QuotaFull }

public sealed record TrashedSurvey(int SurveyID, string Title, int ResponseCount, DateTime DeletedAt, DateTime PurgeAt);

public sealed record SaveResult(SaveOutcome Outcome, string? Revision = null, List<ValidationIssue>? Issues = null);
