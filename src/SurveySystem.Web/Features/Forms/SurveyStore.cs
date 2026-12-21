using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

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

/// <summary>
/// Owner-side survey storage. Every query is scoped by OwnerID, so a survey that belongs to someone else is
/// indistinguishable from one that does not exist (404, never 403). Published versions are immutable and cached.
/// </summary>
public sealed class SurveyStore(Db db, IMemoryCache cache, IOptions<PlatformOptions> platform, StorageGuard storage, AppMetrics metrics)
{
    private const string Columns = "SurveyID, PublicId, OwnerID, Title, Status, DraftJson, PublishedVersion, ResponseCount, MaxResponses, CloseAt, " +
                                   "PublicResults, CreatedAt, UpdatedAt, LastResponseAt, RowVer";
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789"; // no l/o/0/1: easy to read aloud and type from a slide

    public PlatformOptions Limits => platform.Value;

    public static string NewPublicId()
    {
        Span<char> chars = stackalloc char[10];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    public static bool IsPublicId(string? id) => id is { Length: 10 } && id.All(c => Alphabet.Contains(c));

    public async Task<IReadOnlyList<SurveyRecord>> ListAsync(int ownerId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<SurveyRecord>(new CommandDefinition(
            "SELECT " + Columns + " FROM dbo.Surveys WHERE OwnerID = @ownerId AND DeletedAt IS NULL ORDER BY UpdatedAt DESC, SurveyID DESC", new { ownerId }, cancellationToken: ct))).ToList();
    }

    public async Task<SurveyRecord?> GetAsync(int ownerId, int surveyId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<SurveyRecord>(new CommandDefinition(
            "SELECT " + Columns + " FROM dbo.Surveys WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL", new { surveyId, ownerId }, cancellationToken: ct));
    }

    public async Task<SurveyRecord?> GetByPublicIdAsync(string publicId, CancellationToken ct = default)
    {
        if (!IsPublicId(publicId)) return null;
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<SurveyRecord>(new CommandDefinition(
            "SELECT " + Columns + " FROM dbo.Surveys WHERE PublicId = @publicId AND DeletedAt IS NULL",
            new { publicId = new DbString { Value = publicId, IsAnsi = true, IsFixedLength = true, Length = 10 } }, cancellationToken: ct)); // CHAR(10): seek, not scan
    }

    /// <summary>Creates a draft. The per-account quota is enforced inside the transaction under a lock on the owner's row,
    /// so parallel requests cannot exceed it. Returns null when the quota is used up.</summary>
    /// <summary>True while the database is nearly full: creating and duplicating surveys is refused (see <see cref="StorageGuard"/>).</summary>
    public async ValueTask<bool> StorageFullAsync(CancellationToken ct = default) => await storage.IsFullAsync(ct);

    /// <summary>New survey id, or null when the owner's quota is used up or storage is full.</summary>
    public async Task<int?> CreateAsync(int ownerId, FormDefinition definition, CancellationToken ct = default)
    {
        if (await storage.IsFullAsync(ct)) return null;
        var json = definition.ToJson();
        var title = TitleOf(definition);
        for (var attempt = 0; ; attempt++)
        {
            await using var c = await db.OpenAsync(ct);
            await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
            await c.ExecuteAsync(new CommandDefinition("SELECT 1 FROM dbo.Accounts WITH (UPDLOCK, ROWLOCK) WHERE AccountID = @ownerId", new { ownerId }, tx, cancellationToken: ct));
            var count = await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM dbo.Surveys WHERE OwnerID = @ownerId AND DeletedAt IS NULL", new { ownerId }, tx, cancellationToken: ct));
            if (count >= Limits.MaxSurveysPerAccount)
            {
                metrics.Forms("quota-reached");
                return null;
            }
            try
            {
                var id = await c.ExecuteScalarAsync<int>(new CommandDefinition("""
                    INSERT INTO dbo.Surveys (PublicId, OwnerID, Title, DraftJson) OUTPUT INSERTED.SurveyID
                    VALUES (@pid, @ownerId, @title, @json)
                    """, new { pid = NewPublicId(), ownerId, title, json }, tx, cancellationToken: ct));
                await tx.CommitAsync(ct);
                metrics.Forms("created");
                return id;
            }
            catch (SqlException ex) when (Db.IsUniqueViolation(ex, out var index) && index == "UX_Surveys_PublicId" && attempt < 3)
            {
                await tx.RollbackAsync(ct); // 1 in 10^15 public-id collision: pick another
            }
        }
    }

    public async Task<int?> DuplicateAsync(int ownerId, int surveyId, string copySuffix, CancellationToken ct = default)
    {
        var source = await GetAsync(ownerId, surveyId, ct);
        if (source is null) return null;
        var def = FormDefinition.Parse(source.DraftJson);
        foreach (var lang in def.Languages)
        {
            var current = lang == "ar" ? def.Title.Ar : def.Title.En;
            if (string.IsNullOrWhiteSpace(current)) continue;
            var copy = (current + " " + copySuffix).Trim();
            if (copy.Length > DefinitionValidator.MaxTitle) copy = copy[..DefinitionValidator.MaxTitle];
            if (lang == "ar") def.Title.Ar = copy; else def.Title.En = copy;
        }
        return await CreateAsync(ownerId, def, ct);
    }

    public async Task<SaveResult> SaveDraftAsync(int ownerId, int surveyId, string? json, string? revision, CancellationToken ct = default)
    {
        var (def, issues) = DefinitionValidator.Validate(json, Limits, forPublish: false);
        if (def is null) return new SaveResult(SaveOutcome.Invalid, Issues: issues);
        byte[]? expected = null;
        if (!string.IsNullOrEmpty(revision))
        {
            try { expected = Convert.FromBase64String(revision); } catch (FormatException) { return new SaveResult(SaveOutcome.Conflict); }
        }
        await using var c = await db.OpenAsync(ct);
        // Optimistic concurrency: a second tab editing the same survey cannot silently overwrite the first.
        var newRev = await c.QuerySingleOrDefaultAsync<byte[]>(new CommandDefinition("""
            UPDATE dbo.Surveys SET DraftJson = @json, Title = @title, UpdatedAt = SYSUTCDATETIME()
            OUTPUT INSERTED.RowVer
            WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL AND (@expected IS NULL OR RowVer = @expected)
            """, new { json = def.ToJson(), title = TitleOf(def), surveyId, ownerId, expected }, cancellationToken: ct));
        if (newRev is not null) return new SaveResult(SaveOutcome.Saved, Convert.ToBase64String(newRev));
        var exists = await c.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.Surveys WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL", new { surveyId, ownerId }, cancellationToken: ct));
        return new SaveResult(exists == 0 ? SaveOutcome.NotFound : SaveOutcome.Conflict);
    }

    /// <summary>Freezes the current draft as the next immutable version and opens the survey (unless suspended).</summary>
    public async Task<(int? Version, List<ValidationIssue> Issues)> PublishAsync(int ownerId, int surveyId, CancellationToken ct = default)
    {
        var survey = await GetAsync(ownerId, surveyId, ct);
        if (survey is null) return (null, [new("Builder.Error.NotFound")]);
        if (survey.Status == SurveyStatus.Suspended) return (null, [new("Builder.Error.Suspended")]);
        var (def, issues) = DefinitionValidator.Validate(survey.DraftJson, Limits, forPublish: true);
        if (def is null) return (null, issues);

        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var version = await c.ExecuteScalarAsync<int>(new CommandDefinition("""
            DECLARE @v INT = (SELECT ISNULL(MAX(Version), 0) + 1 FROM dbo.SurveyVersions WITH (UPDLOCK, HOLDLOCK) WHERE SurveyID = @surveyId);
            INSERT INTO dbo.SurveyVersions (SurveyID, Version, DefinitionJson) VALUES (@surveyId, @v, @json);
            UPDATE dbo.Surveys SET PublishedVersion = @v, Status = CASE WHEN Status = 3 THEN 3 ELSE 1 END, UpdatedAt = SYSUTCDATETIME()
             WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL;
            SELECT @v;
            """, new { surveyId, ownerId, json = def.ToJson() }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        metrics.Forms("published");
        return (version, []);
    }

    public async Task<bool> SetOpenAsync(int ownerId, int surveyId, bool open, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Surveys SET Status = @status, UpdatedAt = SYSUTCDATETIME()
             WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL AND PublishedVersion IS NOT NULL AND Status IN (1, 2)
            """, new { status = open ? SurveyStatus.Open : SurveyStatus.Closed, surveyId, ownerId }, cancellationToken: ct)) == 1;
    }

    public async Task<bool> UpdateSettingsAsync(int ownerId, int surveyId, int? maxResponses, DateTime? closeAtUtc, bool publicResults, CancellationToken ct = default)
    {
        if (maxResponses is < 1) maxResponses = null;
        if (maxResponses > Limits.MaxResponsesPerSurvey) maxResponses = Limits.MaxResponsesPerSurvey;
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteAsync(new CommandDefinition("""
            UPDATE dbo.Surveys SET MaxResponses = @maxResponses, CloseAt = @closeAtUtc, PublicResults = @publicResults, UpdatedAt = SYSUTCDATETIME()
             WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL
            """, new { maxResponses, closeAtUtc, publicResults, surveyId, ownerId }, cancellationToken: ct)) == 1;
    }

    public const int TrashDays = 7;

    /// <summary>Moves the survey to the trash: hidden everywhere, link dead, restorable for <see cref="TrashDays"/> days (D-19).</summary>
    public async Task<bool> DeleteAsync(int ownerId, int surveyId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        var ok = await c.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Surveys SET DeletedAt = SYSUTCDATETIME() WHERE SurveyID = @surveyId AND OwnerID = @ownerId AND DeletedAt IS NULL",
            new { surveyId, ownerId }, cancellationToken: ct)) == 1;
        if (ok) metrics.Forms("deleted");
        return ok;
    }

    public async Task<IReadOnlyList<TrashedSurvey>> TrashAsync(int ownerId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<TrashedSurvey>(new CommandDefinition("""
            SELECT SurveyID, Title, ResponseCount, DeletedAt, DATEADD(DAY, @days, DeletedAt) AS PurgeAt
              FROM dbo.Surveys WHERE OwnerID = @ownerId AND DeletedAt IS NOT NULL ORDER BY DeletedAt DESC
            """, new { ownerId, days = TrashDays }, cancellationToken: ct))).ToList();
    }

    /// <summary>Takes a survey out of the trash, unless that would exceed the owner's quota (same lock as <see cref="CreateAsync"/>).</summary>
    public async Task<RestoreOutcome> RestoreAsync(int ownerId, int surveyId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("SELECT 1 FROM dbo.Accounts WITH (UPDLOCK, ROWLOCK) WHERE AccountID = @ownerId", new { ownerId }, tx, cancellationToken: ct));
        var row = await c.QuerySingleOrDefaultAsync<(int Active, int Trashed)>(new CommandDefinition("""
            SELECT (SELECT COUNT(*) FROM dbo.Surveys WHERE OwnerID = @ownerId AND DeletedAt IS NULL),
                   (SELECT COUNT(*) FROM dbo.Surveys WHERE OwnerID = @ownerId AND SurveyID = @surveyId AND DeletedAt IS NOT NULL)
            """, new { ownerId, surveyId }, tx, cancellationToken: ct));
        if (row.Trashed == 0) return RestoreOutcome.NotFound;
        if (row.Active >= Limits.MaxSurveysPerAccount) return RestoreOutcome.QuotaFull;
        await c.ExecuteAsync(new CommandDefinition("UPDATE dbo.Surveys SET DeletedAt = NULL, UpdatedAt = SYSUTCDATETIME() WHERE SurveyID = @surveyId AND OwnerID = @ownerId",
            new { ownerId, surveyId }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        metrics.Forms("restored");
        return RestoreOutcome.Restored;
    }

    public async Task<bool> DeleteResponseAsync(int ownerId, int surveyId, long responseId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteAsync(new CommandDefinition("""
            DELETE r FROM dbo.FormResponses r JOIN dbo.Surveys s ON s.SurveyID = r.SurveyID
             WHERE r.ResponseID = @responseId AND r.SurveyID = @surveyId AND s.OwnerID = @ownerId;
            IF @@ROWCOUNT = 1 UPDATE dbo.Surveys SET ResponseCount = ResponseCount - 1 WHERE SurveyID = @surveyId AND ResponseCount > 0;
            """, new { responseId, surveyId, ownerId }, cancellationToken: ct)) > 0;
    }

    /// <summary>A published version (immutable, so cached without expiry pressure beyond memory limits).</summary>
    public async Task<FormDefinition?> GetVersionAsync(int surveyId, int version, CancellationToken ct = default)
    {
        var key = $"form:{surveyId}:{version}";
        if (cache.TryGetValue(key, out FormDefinition? def)) return def;
        await using var c = await db.OpenAsync(ct);
        var json = await c.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT DefinitionJson FROM dbo.SurveyVersions WHERE SurveyID = @surveyId AND Version = @version", new { surveyId, version }, cancellationToken: ct));
        if (json is null) return null;
        def = FormDefinition.Parse(json);
        cache.Set(key, def, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromMinutes(30) });
        return def;
    }

    public async Task<IReadOnlyList<(int Version, DateTime PublishedAt)>> VersionsAsync(int surveyId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<(int, DateTime)>(new CommandDefinition(
            "SELECT Version, PublishedAt FROM dbo.SurveyVersions WHERE SurveyID = @surveyId ORDER BY Version", new { surveyId }, cancellationToken: ct))).ToList();
    }

    private static string TitleOf(FormDefinition def)
    {
        var t = def.T(def.Title, def.Primary).Trim();
        if (t.Length == 0) t = "—";
        return t.Length > 200 ? t[..200] : t;
    }
}
