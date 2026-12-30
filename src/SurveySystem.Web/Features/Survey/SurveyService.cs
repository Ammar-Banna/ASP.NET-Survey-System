using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Survey;

public sealed class SurveyInput
{
    public string? Email { get; set; }
    public string? FullName { get; set; }
    public int? AgeId { get; set; }
    public int? GenderId { get; set; }
    public int? CountryId { get; set; }
    public List<int> SkillIds { get; set; } = [];
    public bool Consent { get; set; }
    public string? SubmissionToken { get; set; }
}

public enum SubmitOutcome { Created, Replayed, DuplicateEmail, Invalid, Minor }

public sealed record SubmitResult(SubmitOutcome Outcome, IReadOnlyDictionary<string, string>? Errors = null, int? ResponseId = null);

/// <summary>Validates and atomically stores a survey response (+ skills + confirmation e-mail outbox row).</summary>
public sealed class SurveyService(Db db, LookupService lookups, IOptions<SurveyOptions> options, AppMetrics metrics, ILogger<SurveyService> logger)
{
    /// <summary>Returns field → error-key map (keys are localised by the page).</summary>
    public async Task<(Dictionary<string, string> Errors, ValidatedSurvey? Value, bool Minor)> ValidateAsync(SurveyInput input, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var data = await lookups.GetAsync(ct);

        var email = InputRules.NormalizeEmail(input.Email);
        if (string.IsNullOrWhiteSpace(input.Email)) errors["Email"] = "Error.Email.Required";
        else if (email is null) errors["Email"] = "Error.Email.Invalid";

        var name = InputRules.NormalizeName(input.FullName);
        if (string.IsNullOrWhiteSpace(input.FullName)) errors["FullName"] = "Error.Name.Required";
        else if (name is null) errors["FullName"] = "Error.Name.Invalid";

        var age = data.Ages.FirstOrDefault(a => a.Id == input.AgeId);
        if (age is null) errors["AgeId"] = "Error.Age.Required";

        if (data.Genders.All(g => g.Id != input.GenderId)) errors["GenderId"] = "Error.Gender.Required";
        if (data.Countries.All(c => c.Id != input.CountryId)) errors["CountryId"] = "Error.Country.Required";

        var skills = input.SkillIds.Distinct().ToList();
        if (skills.Any(s => data.Skills.All(k => k.Id != s))) errors["SkillIds"] = "Error.Skills.Invalid";

        if (!input.Consent) errors["Consent"] = "Error.Consent.Required";

        if (!Guid.TryParse(input.SubmissionToken, out var token) || token == Guid.Empty) errors["Form"] = "Error.Form.Expired";

        // Age gate: minors are not stored at all (no parental-consent flow exists).
        if (age is { Flag: true }) return (errors, null, true);

        if (errors.Count > 0) return (errors, null, false);
        return (errors, new ValidatedSurvey(email!, name!, age!.Id, input.GenderId!.Value, input.CountryId!.Value, skills, token), false);
    }

    public async Task<SubmitResult> SubmitAsync(SurveyInput input, string culture, CancellationToken ct)
    {
        var (errors, value, minor) = await ValidateAsync(input, ct);
        if (minor) { metrics.Submission("minor"); return new SubmitResult(SubmitOutcome.Minor); }
        if (value is null) { metrics.Submission("invalid"); return new SubmitResult(SubmitOutcome.Invalid, errors); }

        var sw = Stopwatch.StartNew();
        try
        {
            var inserted = await InsertWithDeadlockRetryAsync(value, culture, ct);
            if (inserted is not int id) return await AlreadyTakenAsync(value, ct);
            metrics.Submission("created");
            logger.LogInformation("Survey response {ResponseId} stored", id);
            return new SubmitResult(SubmitOutcome.Created, ResponseId: id);
        }
        catch (SqlException ex) when (Db.IsUniqueViolation(ex, out var index))
        {
            // Last line of defence (the unique indexes still enforce the rules if the guarded insert is ever bypassed).
            if (index == "UX_SurveyResponses_SubmissionToken") { metrics.Submission("replayed"); return new SubmitResult(SubmitOutcome.Replayed); }
            return await AlreadyTakenAsync(value, ct);
        }
        finally
        {
            metrics.SubmitDuration(sw.Elapsed.TotalMilliseconds);
        }
    }

    /// <summary>The e-mail is taken: either by this very form (a replay → idempotent success) or by someone else.</summary>
    private async Task<SubmitResult> AlreadyTakenAsync(ValidatedSurvey value, CancellationToken ct)
    {
        if (await TokenExistsAsync(value.Token, ct))
        {
            // Same form posted again (double click / refresh / client retry): idempotent success, no second row.
            metrics.Submission("replayed");
            return new SubmitResult(SubmitOutcome.Replayed);
        }
        metrics.Submission("duplicate");
        return new SubmitResult(SubmitOutcome.DuplicateEmail, new Dictionary<string, string> { ["Email"] = "Error.Email.Duplicate" });
    }

    /// <summary>
    /// Under heavy contention on the same unique key SQL Server can pick a deadlock victim (1205) instead of
    /// reporting a duplicate (seen with 500 concurrent submissions of one e-mail). The victim's transaction was
    /// rolled back entirely, so retrying is safe; the idempotency key keeps a retried submission from counting twice.
    /// </summary>
    private async Task<int?> InsertWithDeadlockRetryAsync(ValidatedSurvey value, string culture, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await InsertAsync(value, culture, ct);
            }
            catch (SqlException ex) when (ex.Number == 1205 && attempt < 4)
            {
                metrics.Submission("deadlock-retry");
                await Task.Delay(Random.Shared.Next(10, 40) * attempt, ct);
            }
        }
    }

    private async Task<int?> InsertAsync(ValidatedSurvey value, string culture, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        // One transaction, three set-based statements: response, all skills (OPENJSON, no N+1), outbox row.
        // The NOT EXISTS probe takes an update range lock on this e-mail key FIRST, so racers for the same
        // e-mail queue on one lock in one order (no deadlocks) and the losers see the winner's row: 0 rows inserted.
        var inserted = await connection.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO dbo.SurveyResponses (Email, EmailNormalized, FullName, AgeID, GenderID, CountryID, SubmissionToken, ConsentVersion, ConsentAt, Culture)
            OUTPUT INSERTED.ResponseID
            SELECT @Email, @EmailKey, @FullName, @AgeId, @GenderId, @CountryId, @Token, @ConsentVersion, SYSUTCDATETIME(), @Culture
             WHERE NOT EXISTS (SELECT 1 FROM dbo.SurveyResponses WITH (UPDLOCK, HOLDLOCK) WHERE EmailNormalized = @EmailKey);
            """,
            new
            {
                value.Email, EmailKey = InputRules.EmailKey(value.Email), value.FullName, value.AgeId, value.GenderId, value.CountryId,
                value.Token, options.Value.ConsentVersion, Culture = culture,
            }, tx, cancellationToken: ct));
        if (inserted is not int id) return null; // e-mail already taken; nothing was written

        if (value.SkillIds.Count > 0)
        {
            // LOOP JOIN makes the foreign-key check look up this one response. Left to choose, SQL Server scans the whole table
            // while it is small, and then every submission waits for every other unfinished one.
            await connection.ExecuteAsync(new CommandDefinition("""
                INSERT INTO dbo.ResponseSkills (ResponseID, SkillID)
                SELECT @id, CAST([value] AS INT) FROM OPENJSON(@skills)
                OPTION (LOOP JOIN);
                """,
                new { id, skills = JsonSerializer.Serialize(value.SkillIds) }, tx, cancellationToken: ct));
        }

        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO dbo.OutboxMessages (MessageType, Payload, DedupKey) VALUES ('survey-confirmation', @payload, @dedup);",
            new
            {
                payload = JsonSerializer.Serialize(new ConfirmationEmail(value.Email, value.FullName, culture, id)),
                dedup = $"survey-confirmation:{id}",
            }, tx, cancellationToken: ct));

        await tx.CommitAsync(ct);
        return id;
    }

    private async Task<bool> TokenExistsAsync(Guid token, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.SurveyResponses WHERE SubmissionToken = @token", new { token }, cancellationToken: ct)) > 0;
    }
}

public sealed record ValidatedSurvey(string Email, string FullName, int AgeId, int GenderId, int CountryId, List<int> SkillIds, Guid Token);

public sealed record ConfirmationEmail(string To, string Name, string Culture, int ResponseId);
