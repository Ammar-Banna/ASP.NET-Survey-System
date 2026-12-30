using System.Net;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Tests.Integration;

/// <summary>Editing a published survey must not lose, hide or miscount the answers already given.</summary>
public partial class PlatformTests
{
    private static string OneQuestion(string question, string settings = "{}") =>
        $$"""{"v":1,"primary":"en","languages":["en"],"title":{"en":"History"},"settings":{{settings}},"sections":[{"key":"s1","questions":[{{question}}]}]}""";

    private const string ThreeFruits = """{"key":"q1","type":"single","title":{"en":"Fruit"},"options":[{"key":"o1","label":{"en":"Apple"}},{"key":"o2","label":{"en":"Pear"}},{"key":"o3","label":{"en":"Fig"},"correct":true}]}""";
    private const string TwoFruits = """{"key":"q1","type":"single","title":{"en":"Fruit"},"options":[{"key":"o1","label":{"en":"Apple"}},{"key":"o2","label":{"en":"Pear"}}]}""";

    private async Task RepublishAsync(int owner, int survey, string json)
    {
        Assert.Equal(SaveOutcome.Saved, (await WithStoreAsync(s => s.SaveDraftAsync(owner, survey, json, null))).Outcome);
        Assert.NotNull((await WithStoreAsync(s => s.PublishAsync(owner, survey))).Version);
    }

    [Fact]
    public async Task Answers_to_a_removed_option_stay_in_results_and_export()
    {
        var (client, owner) = await MemberAsync("history@example.com");
        var (id, pid) = await PublishedAsync(owner, OneQuestion(ThreeFruits));
        foreach (var pick in new[] { "o1", "o3", "o3" }) await AnswerAsync(App.Browser(), pid, ("a.q1", pick));
        await RepublishAsync(owner, id, OneQuestion(TwoFruits));

        var html = await client.GetStringAsync($"/Me/Surveys/{id}/Results");
        Assert.Contains("title=\"Fig: 2 (67%)\"", html);
        Assert.Contains("Removed option", html);
        var csv = await client.GetStringAsync($"/Me/Surveys/{id}/export");
        Assert.Equal(2, csv.Split("Fig").Length - 1);
    }

    [Fact]
    public async Task Changing_the_type_keeps_old_answers_apart_from_new_ones()
    {
        var (client, owner) = await MemberAsync("retype@example.com");
        var (id, pid) = await PublishedAsync(owner, OneQuestion(TwoFruits));
        await AnswerAsync(App.Browser(), pid, ("a.q1", "o1"));
        await RepublishAsync(owner, id, OneQuestion("""{"key":"q1","type":"rating","title":{"en":"Fruit"},"max":5}"""));
        await AnswerAsync(App.Browser(), pid, ("a.q1", "4"));

        var html = await client.GetStringAsync($"/Me/Surveys/{id}/Results");
        Assert.Contains("id=\"res-q1\"", html);
        Assert.Contains("id=\"res-q1-v1\"", html);
        Assert.Contains("title=\"Apple: 1 (100%)\"", html);
        Assert.Contains("title=\"4: 1\"", html);
        var csv = (await client.GetStringAsync($"/Me/Surveys/{id}/export")).Split("\r\n");
        Assert.EndsWith(",,Apple", csv[1]);     // first answer: nothing for the rating, not " / 5"
        Assert.EndsWith(",4 / 5,", csv[2]);
    }

    [Fact]
    public async Task Many_published_versions_do_not_slow_results_down()
    {
        var (client, owner) = await MemberAsync("versions@example.com");
        var (id, pid) = await PublishedAsync(owner, OneQuestion(TwoFruits));
        await AnswerAsync(App.Browser(), pid, ("a.q1", "o1"));
        await App.ScalarAsync<int>("""
            INSERT INTO SurveyVersions (SurveyID, Version, DefinitionJson)
            SELECT @id, n.v, x.DefinitionJson FROM (SELECT TOP (2000) 1 + ROW_NUMBER() OVER (ORDER BY a.object_id) AS v FROM sys.all_objects a) n
             CROSS JOIN (SELECT DefinitionJson FROM SurveyVersions WHERE SurveyID = @id) x;
            UPDATE Surveys SET PublishedVersion = 2001 WHERE SurveyID = @id; SELECT 0
            """, new { id });
        var loaded = await WithStoreAsync(s => s.AnsweredVersionsAsync(id, 2001));
        Assert.Equal([1, 2001], loaded.Keys.Order()); // only what was answered, plus the latest
        Assert.Contains("title=\"Apple: 1 (100%)\"", await client.GetStringAsync($"/Me/Surveys/{id}/Results"));
    }

    [Fact]
    public async Task Emoji_survive_in_titles_and_answers()
    {
        var (client, owner) = await MemberAsync("emoji@example.com");
        var (id, pid) = await PublishedAsync(owner, OneQuestion("""{"key":"q1","type":"short_text","required":true,"title":{"en":"Fruit 🍎?"}}"""));
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, ("a.q1", "👨‍👩‍👧"))).StatusCode);
        Assert.Equal("👨‍👩‍👧", await App.ScalarAsync<string>("SELECT TextValue FROM FormAnswers"));
        Assert.Contains("Fruit 🍎?", WebUtility.HtmlDecode(await client.GetStringAsync($"/Me/Surveys/{id}/Results")));
    }

    [Fact]
    public async Task A_public_live_wall_hides_the_answer_key_until_the_quiz_closes()
    {
        var (_, owner) = await MemberAsync("quizkey@example.com");
        var (id, pid) = await PublishedAsync(owner, OneQuestion(ThreeFruits, """{"quiz":true}"""));
        await WithStoreAsync(s => s.UpdateSettingsAsync(owner, id, null, null, publicResults: true));
        await AnswerAsync(App.Browser(), pid, ("a.q1", "o1"));

        Assert.DoesNotContain("Correct", await App.Browser().GetStringAsync($"/s/{pid}/live?handler=Fragment"));
        await WithStoreAsync(s => s.SetOpenAsync(owner, id, false));
        Assert.Contains("Correct", await App.Browser().GetStringAsync($"/s/{pid}/live?handler=Fragment"));
    }
}

/// <summary>With the results cache on, as in production.</summary>
public sealed class CachedResultsTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    protected override IDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Caching:ResultsTtlSeconds"] = "60" };

    [Fact]
    public async Task Opening_the_live_wall_does_not_empty_the_owners_results()
    {
        await using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(App.Services);
        var owner = await App.ScalarAsync<int>("""
            INSERT INTO Accounts (Email, EmailNormalized, DisplayName, PasswordHash, EmailVerifiedAt) OUTPUT INSERTED.AccountID
            VALUES ('wall@example.com', 'wall@example.com', 'Wall', 'x', SYSUTCDATETIME())
            """);
        var store = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<SurveyStore>(scope.ServiceProvider);
        var id = (await store.CreateAsync(owner, FormDefinition.Parse("""
            {"v":1,"primary":"en","languages":["en"],"title":{"en":"Wall"},"settings":{},"sections":[{"key":"s1","questions":[{"key":"q1","type":"short_text","title":{"en":"Say"}}]}]}
            """)))!.Value;
        await store.PublishAsync(owner, id);
        await store.UpdateSettingsAsync(owner, id, null, null, publicResults: true);
        await App.ScalarAsync<int>("""
            INSERT INTO FormResponses (SurveyID, Version, SubmissionToken, Culture) VALUES (@id, 1, NEWID(), 'en');
            INSERT INTO FormAnswers (ResponseID, Seq, SurveyID, QuestionKey, TextValue) VALUES (SCOPE_IDENTITY(), 0, @id, 'q1', N'secret words'); SELECT 0
            """, new { id });
        var survey = (await store.GetAsync(owner, id))!;
        var results = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ResultsService>(scope.ServiceProvider);
        await results.GetAsync(survey, "en", null, null, default);

        Assert.DoesNotContain("secret", await App.Browser().GetStringAsync($"/s/{survey.PublicId}/live"));
        Assert.Equal(["secret words"], (await results.GetAsync(survey, "en", null, null, default)).Questions[0].RecentTexts);
    }
}
