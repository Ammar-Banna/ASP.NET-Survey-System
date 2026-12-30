using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

public enum RespondOutcome { Created, Replayed, Invalid, Duplicate, Closed }

public sealed record RespondResult(RespondOutcome Outcome, long? ResponseId = null, ParsedResponse? Parsed = null, Dictionary<string, string>? Errors = null);

/// <summary>
/// Stores answers to a user-built survey. One transaction: a guarded counter UPDATE (open, before the close date,
/// under the owner's and the platform's caps) admits the response, then the response row, then all answer rows via
/// OPENJSON. If the guard admits nobody, nothing is written: caps hold under any concurrency.
/// </summary>
public sealed class ResponseService(Db db, IOptions<PlatformOptions> platform, StorageGuard storage, AppMetrics metrics, ILogger<ResponseService> logger)
{
    public const string BrowserCookie = "rid";

    public async Task<RespondResult> SubmitAsync(SurveyRecord survey, FormDefinition def, IFormCollection form, string culture,
                                                 string? browserId, CancellationToken ct)
    {
        var limits = platform.Value;
        if (!survey.AcceptsResponses(limits.MaxResponsesPerSurvey)) return new RespondResult(RespondOutcome.Closed);
        if (await storage.IsFullAsync(ct)) { metrics.Forms("respond-storage-full"); return new RespondResult(RespondOutcome.Closed); }
        if (!Guid.TryParse(form["token"], out var token)) return new RespondResult(RespondOutcome.Invalid, Errors: new() { ["form"] = "Error.Form.Expired" });

        var parsed = FormLogic.Parse(def, form, limits);
        var errors = new Dictionary<string, string>(parsed.Errors);

        string? email = null;
        byte[]? dedup = null;
        switch (def.Settings.Dedup)
        {
            case DedupModes.Email:
                email = InputRules.NormalizeEmail(form[FormLogic.EmailField]);
                if (email is null)
                    errors[FormLogic.EmailField] = string.IsNullOrWhiteSpace(form[FormLogic.EmailField]) ? "Error.Email.Required" : "Error.Email.Invalid";
                else dedup = DedupKey(survey.SurveyID, "email:" + InputRules.EmailKey(email));
                break;
            case DedupModes.Browser when !string.IsNullOrEmpty(browserId):
                dedup = DedupKey(survey.SurveyID, "browser:" + browserId);
                break;
        }
        if (errors.Count > 0)
        {
            metrics.Forms("respond-invalid");
            return new RespondResult(RespondOutcome.Invalid, Parsed: parsed, Errors: errors);
        }

        int? duration = long.TryParse(form["started"], out var startedMs)
            ? (int)Math.Clamp((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - startedMs) / 1000, 0, 86_400) : null;

        var rows = parsed.Answers.Values.SelectMany(x => x).Select((a, i) => new
        {
            seq = i, q = a.QuestionKey, o = a.OptionKey, r = a.RowKey, n = a.Number, t = a.Text,
        }).ToList();

        var sw = Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var c = await db.OpenAsync(ct);
                await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
                var admitted = await c.ExecuteAsync(new CommandDefinition("""
                    UPDATE dbo.Surveys SET ResponseCount = ResponseCount + 1, LastResponseAt = SYSUTCDATETIME()
                     WHERE SurveyID = @id AND Status = 1 AND PublishedVersion IS NOT NULL AND DeletedAt IS NULL
                       AND (CloseAt IS NULL OR CloseAt > SYSUTCDATETIME())
                       AND (MaxResponses IS NULL OR ResponseCount < MaxResponses)
                       AND ResponseCount < @platformMax
                    """, new { id = survey.SurveyID, platformMax = limits.MaxResponsesPerSurvey }, tx, cancellationToken: ct));
                if (admitted == 0)
                {
                    await tx.RollbackAsync(ct);
                    metrics.Forms("respond-closed");
                    return new RespondResult(RespondOutcome.Closed);
                }
                long responseId;
                try
                {
                    responseId = await c.ExecuteScalarAsync<long>(new CommandDefinition("""
                        INSERT INTO dbo.FormResponses (SurveyID, Version, SubmissionToken, DedupKey, RespondentEmail, Culture, Score, MaxScore, DurationSeconds)
                        OUTPUT INSERTED.ResponseID
                        VALUES (@id, @version, @token, @dedup, @email, @culture, @score, @max, @duration)
                        """, new
                    {
                        id = survey.SurveyID, version = survey.PublishedVersion, token, dedup, email, culture,
                        score = parsed.Score, max = parsed.MaxScore, duration,
                    }, tx, cancellationToken: ct));
                }
                catch (SqlException ex) when (Db.IsUniqueViolation(ex, out var index))
                {
                    await tx.RollbackAsync(ct);
                    if (index == "UX_FormResponses_Token")
                    {
                        metrics.Forms("respond-replayed");
                        return new RespondResult(RespondOutcome.Replayed, await ResponseIdByTokenAsync(token, ct), parsed);
                    }
                    metrics.Forms("respond-duplicate");
                    return new RespondResult(RespondOutcome.Duplicate);
                }
                if (rows.Count > 0)
                {
                    // LOOP JOIN: see SurveyService.InsertAsync.
                    await c.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO dbo.FormAnswers (ResponseID, Seq, SurveyID, QuestionKey, OptionKey, RowKey, NumberValue, TextValue)
                        SELECT @responseId, seq, @id, q, o, r, n, t
                          FROM OPENJSON(@rows) WITH (seq SMALLINT, q VARCHAR(16), o VARCHAR(16), r VARCHAR(16), n DECIMAL(18,4), t NVARCHAR(2000))
                        OPTION (LOOP JOIN);
                        """, new { responseId, id = survey.SurveyID, rows = JsonSerializer.Serialize(rows) }, tx, cancellationToken: ct));
                }
                await tx.CommitAsync(ct);
                metrics.Forms("respond-created");
                metrics.SubmitDuration(sw.Elapsed.TotalMilliseconds);
                return new RespondResult(RespondOutcome.Created, responseId, parsed);
            }
            catch (SqlException ex) when (ex.Number == 1205 && attempt < 4)
            {
                logger.LogInformation("Deadlock on survey {SurveyId} submit, retry {Attempt}", survey.SurveyID, attempt);
                await Task.Delay(Random.Shared.Next(10, 40) * attempt, ct);
            }
        }
    }

    private async Task<long?> ResponseIdByTokenAsync(Guid token, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT ResponseID FROM dbo.FormResponses WHERE SubmissionToken = @token", new { token }, cancellationToken: ct));
    }

    /// <summary>Per-survey hash: the raw browser id or e-mail is never used as a key, and keys can't be linked across surveys.</summary>
    public static byte[] DedupKey(int surveyId, string value) => SHA256.HashData(Encoding.UTF8.GetBytes($"survey:{surveyId}:{value}"));

    public async Task<bool> AlreadyAnsweredAsync(int surveyId, string? browserId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(browserId)) return false;
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.FormResponses WHERE SurveyID = @surveyId AND DedupKey = @key",
            new { surveyId, key = DedupKey(surveyId, "browser:" + browserId) }, cancellationToken: ct)) > 0;
    }

    public async Task ReportAsync(int surveyId, string reason, string? details, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        // At most 20 open reports per survey: a flood can't fill the table.
        await c.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dbo.SurveyReports (SurveyID, Reason, Details)
            SELECT @surveyId, @reason, @details WHERE (SELECT COUNT(*) FROM dbo.SurveyReports WHERE SurveyID = @surveyId AND ResolvedAt IS NULL) < 20
            """, new { surveyId, reason, details }, cancellationToken: ct));
        metrics.Forms("reported");
    }
}
