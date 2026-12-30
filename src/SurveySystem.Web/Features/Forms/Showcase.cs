using System.Security.Cryptography;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

public sealed class ShowcaseOptions
{
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// The public demo at /demo: the "showcase" template, published by a platform-owned account with public results,
/// so a visitor can feel every question type and then see everyone's answers live. Kept in step with the template
/// on every start, so editing showcase.json and deploying is all it takes to change the demo.
/// </summary>
public sealed class Showcase(Db db, SurveyStore store, Templates templates, IMemoryCache cache, ILogger<Showcase> logger)
{
    // .invalid is reserved (RFC 2606): no mail can ever be delivered to it, and nobody can register it.
    public const string Email = "showcase@survey-system.invalid";
    private const string CacheKey = "showcase:public-id";

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var template = templates.Find("showcase") ?? throw new InvalidOperationException("showcase template missing");
        var wanted = templates.Instantiate(template, "en").ToJson();
        // Two instances starting together (a rolling restart, an IIS overlapped recycle) must not create two demos.
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(
            "EXEC sp_getapplock @Resource = 'showcase', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 20000", cancellationToken: ct));
        // A pooled connection is not closed when disposed, so the session lock must be released by hand.
        try
        {
            var ownerId = await EnsureOwnerAsync(ct);
            var surveyId = await c.ExecuteScalarAsync<int?>(new CommandDefinition(
                "SELECT TOP 1 SurveyID FROM dbo.Surveys WHERE OwnerID = @ownerId AND DeletedAt IS NULL ORDER BY SurveyID", new { ownerId }, cancellationToken: ct));
            if (surveyId is null)
            {
                surveyId = await store.CreateAsync(ownerId, FormDefinition.Parse(wanted), ct);
                if (surveyId is null) { logger.LogWarning("Showcase survey not created (storage full)"); return; }
            }

            var survey = (await store.GetAsync(ownerId, surveyId.Value, ct))!;
            var live = survey.PublishedVersion is { } v ? (await store.GetVersionAsync(survey.SurveyID, v, ct))?.ToJson() : null;
            if (live != wanted)
            {
                var saved = await store.SaveDraftAsync(ownerId, survey.SurveyID, wanted, survey.Revision, ct);
                var (version, issues) = saved.Outcome == SaveOutcome.Saved ? await store.PublishAsync(ownerId, survey.SurveyID, ct) : (null, saved.Issues ?? []);
                if (version is null) { logger.LogError("Showcase survey not published: {Issues}", string.Join(", ", issues.Select(i => i.Code))); return; }
                logger.LogInformation("Showcase survey published as version {Version}", version);
            }
            if (!survey.PublicResults) await store.UpdateSettingsAsync(ownerId, survey.SurveyID, null, null, publicResults: true, ct);
            cache.Remove(CacheKey);
        }
        finally
        {
            await c.ExecuteAsync(new CommandDefinition(
                "EXEC sp_releaseapplock @Resource = 'showcase', @LockOwner = 'Session'", cancellationToken: CancellationToken.None));
        }
    }

    /// <summary>The demo's public id, or null while it does not exist (a fresh database, or seeding turned off).</summary>
    public async Task<string?> PublicIdAsync(CancellationToken ct = default)
    {
        if (cache.TryGetValue(CacheKey, out string? id)) return id;
        await using var c = await db.OpenAsync(ct);
        id = await c.ExecuteScalarAsync<string?>(new CommandDefinition("""
            SELECT TOP 1 s.PublicId FROM dbo.Surveys s JOIN dbo.Accounts a ON a.AccountID = s.OwnerID
             WHERE a.EmailNormalized = @email AND s.DeletedAt IS NULL AND s.PublishedVersion IS NOT NULL ORDER BY s.SurveyID
            """, new { email = Email }, cancellationToken: ct));
        if (id is not null) cache.Set(CacheKey, id, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10), Size = 1 });
        return id;
    }

    private async Task<int> EnsureOwnerAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var id = await c.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT AccountID FROM dbo.Accounts WHERE EmailNormalized = @email", new { email = Email }, cancellationToken: ct));
        if (id is not null) return id.Value;
        // A real hash of a password nobody knows: the account exists only to own the demo and cannot be signed in to.
        var unusable = new PasswordHasher<object>().HashPassword(new object(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)));
        return await c.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO dbo.Accounts (Email, EmailNormalized, DisplayName, PasswordHash, EmailVerifiedAt)
            OUTPUT INSERTED.AccountID VALUES (@email, @email, N'Survey System', @unusable, SYSUTCDATETIME())
            """, new { email = Email, unusable }, cancellationToken: ct));
    }

    public static async Task EnsureOnStartupAsync(WebApplication app)
    {
        if (!app.Configuration.GetValue("Showcase:Enabled", true)) return;
        using var scope = app.Services.CreateScope();
        try { await scope.ServiceProvider.GetRequiredService<Showcase>().EnsureAsync(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The demo is a nice-to-have: a failure here must never keep the platform from starting.
            app.Logger.LogError(ex, "Showcase survey could not be prepared");
        }
    }
}
