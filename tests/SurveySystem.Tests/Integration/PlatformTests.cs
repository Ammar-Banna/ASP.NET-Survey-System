using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Tests.Unit;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Tests.Integration;

/// <summary>End-to-end checks for the self-service platform: accounts, ownership, publishing and answering.</summary>
public partial class PlatformTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    private const string Password = "Purple-Monkey-Dish-42";

    [GeneratedRegex("name=\"token\" value=\"([^\"]+)\"")] private static partial Regex FormTokenRegex();
    [GeneratedRegex("data-csrf=\"([^\"]+)\"")] private static partial Regex CsrfRegex();

    // ---------- helpers ----------

    private async Task<string> MailLinkAsync(string email, string type)
    {
        var payload = await App.ScalarAsync<string>(
            "SELECT TOP (1) Payload FROM OutboxMessages WHERE MessageType = @type AND Payload LIKE @like ORDER BY MessageID DESC",
            new { type, like = "%" + email + "%" });
        Assert.False(string.IsNullOrEmpty(payload), $"no {type} mail for {email}");
        var mail = JsonSerializer.Deserialize<AccountEmail>(payload)!;
        Assert.DoesNotContain("token=", payload); // the link is encrypted at rest
        return App.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("SurveySystem.Account.MailLink.v1").Unprotect(mail.ProtectedLink);
    }

    private static string TokenOf(string link) => Uri.UnescapeDataString(Regex.Match(link, "token=([^&]+)").Groups[1].Value);

    private async Task<HttpResponseMessage> RegisterAsync(HttpClient client, string email, string password = Password)
    {
        var (_, af) = await Html.GetFormAsync(client, "/Account/Register");
        return await client.PostAsync("/Account/Register", Html.Form(("__RequestVerificationToken", af), ("DisplayName", "Test Member"), ("Email", email), ("Password", password), ("ConfirmPassword", password), ("AcceptTerms", "true")));
    }

    private async Task<HttpResponseMessage> VerifyAsync(HttpClient client, string token)
    {
        var (_, af) = await Html.GetFormAsync(client, "/Account/Verify?token=" + Uri.EscapeDataString(token));
        return await client.PostAsync("/Account/Verify", Html.Form(("__RequestVerificationToken", af), ("token", token)));
    }

    private async Task<(HttpClient Client, int Id)> MemberAsync(string email)
    {
        var client = App.Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await RegisterAsync(client, email)).StatusCode);
        var verified = await VerifyAsync(client, TokenOf(await MailLinkAsync(email, "account-verify")));
        Assert.Equal("/Me?welcome=1", verified.Headers.Location!.OriginalString);
        var id = await App.ScalarAsync<int>("SELECT AccountID FROM Accounts WHERE Email = @email", new { email });
        return (client, id);
    }

    private async Task<T> WithStoreAsync<T>(Func<SurveyStore, Task<T>> action)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<SurveyStore>());
    }

    private async Task<(int Id, string PublicId)> PublishedAsync(int ownerId, string json = FormsRulesTests.BranchingJson)
    {
        var id = await WithStoreAsync(s => s.CreateAsync(ownerId, FormDefinition.Parse(json)));
        Assert.NotNull(id);
        var (version, issues) = await WithStoreAsync(s => s.PublishAsync(ownerId, id!.Value));
        Assert.Empty(issues);
        Assert.Equal(1, version);
        var pid = await App.ScalarAsync<string>("SELECT PublicId FROM Surveys WHERE SurveyID = @id", new { id });
        return (id!.Value, pid);
    }

    private static async Task<HttpResponseMessage> AnswerAsync(HttpClient client, string publicId, params (string, string)[] answers)
    {
        var (html, af) = await Html.GetFormAsync(client, "/s/" + publicId);
        var token = FormTokenRegex().Match(html).Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(token), "answer form not rendered");
        var fields = new List<(string, string)> { ("__RequestVerificationToken", af), ("token", token), ("started", "0") };
        fields.AddRange(answers);
        return await client.PostAsync("/s/" + publicId, Html.Form(fields.ToArray()));
    }

    private static readonly (string, string)[] CatAnswers = [("a.pet", "cat"), ("a.dog_name", "Rex"), ("a.cat_name", "Tom"), ("a.legs", "l4")];

    // ---------- accounts ----------

    [Fact]
    public async Task Verification_link_signs_in_once_and_cannot_be_replayed()
    {
        var client = App.Browser();
        await RegisterAsync(client, "nora@example.com");
        var token = TokenOf(await MailLinkAsync("nora@example.com", "account-verify"));

        // Opening the link (a mail scanner does this) must not consume it: only the POST does.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Verify?token=" + Uri.EscapeDataString(token))).StatusCode);
        var first = await VerifyAsync(client, token);
        Assert.Equal("/Me?welcome=1", first.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Me")).StatusCode);

        var replay = await VerifyAsync(App.Browser(), token);
        Assert.NotEqual(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM AccountTokens WHERE UsedAt IS NOT NULL"));
    }

    [Fact]
    public async Task Unverified_accounts_cannot_sign_in()
    {
        var client = App.Browser();
        await RegisterAsync(client, "late@example.com");
        var (_, af) = await Html.GetFormAsync(client, "/Account/Login");
        var res = await client.PostAsync("/Account/Login", Html.Form(("__RequestVerificationToken", af), ("Email", "late@example.com"), ("Password", Password)));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode); // only shown after the password was proven
        Assert.Contains("/Account/CheckEmail", await res.Content.ReadAsStringAsync());
        var me = await client.GetAsync("/Me");
        Assert.Equal(HttpStatusCode.Redirect, me.StatusCode);
        Assert.StartsWith("/Account/Login", me.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Registering_a_taken_address_reveals_nothing_and_creates_no_account()
    {
        await MemberAsync("taken@example.com");
        var stranger = App.Browser();
        var res = await RegisterAsync(stranger, "Taken@Example.com");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/Account/CheckEmail", res.Headers.Location!.OriginalString); // same answer as a fresh address
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages WHERE MessageType = 'account-exists'"));
    }

    [Fact]
    public async Task Password_reset_rotates_the_stamp_and_signs_out_other_sessions()
    {
        var (session, _) = await MemberAsync("reset@example.com");
        var anon = App.Browser();
        var (_, af) = await Html.GetFormAsync(anon, "/Account/Forgot");
        await anon.PostAsync("/Account/Forgot", Html.Form(("__RequestVerificationToken", af), ("Email", "reset@example.com")));
        var link = await MailLinkAsync("reset@example.com", "password-reset");
        var (_, af2) = await Html.GetFormAsync(anon, link);
        var res = await anon.PostAsync("/Account/Reset", Html.Form(("__RequestVerificationToken", af2), ("Token", TokenOf(link)), ("Password", "Another-Long-Phrase-77"), ("ConfirmPassword", "Another-Long-Phrase-77")));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        var me = await session.GetAsync("/Me");
        Assert.Equal(HttpStatusCode.Redirect, me.StatusCode); // the old cookie is dead
    }

    [Fact]
    public async Task Members_and_admins_stay_in_their_own_areas()
    {
        var (member, _) = await MemberAsync("area@example.com");
        var admin = await LoggedInAdminAsync();

        var memberToAdmin = await member.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.Redirect, memberToAdmin.StatusCode);
        Assert.StartsWith("/Admin/Login", memberToAdmin.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await member.GetAsync("/Admin/Export")).StatusCode);

        var adminToMe = await admin.GetAsync("/Me");
        Assert.Equal(HttpStatusCode.Redirect, adminToMe.StatusCode);
        Assert.StartsWith("/Account/Login", adminToMe.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await App.Browser().GetAsync("/Me/api/surveys/1/draft")).StatusCode);
    }

    // ---------- surveys: quota & ownership ----------

    [Fact]
    public async Task Survey_quota_holds_under_a_burst_of_parallel_creates()
    {
        var (client, id) = await MemberAsync("burst@example.com");
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => WithStoreAsync(s => s.CreateAsync(id, FormDefinition.Blank("en")))));
        Assert.Equal(4, results.Count(r => r is not null));
        Assert.Equal(4, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys WHERE OwnerID = @id", new { id }));

        var (_, af) = await Html.GetFormAsync(client, "/Me/New");
        var res = await client.PostAsync("/Me/New", Html.Form(("__RequestVerificationToken", af), ("template", "")));
        Assert.Equal("/Me/New", res.Headers.Location!.OriginalString); // bounced with a "full" message
    }

    [Fact]
    public async Task Another_members_survey_is_invisible()
    {
        var (_, ownerId) = await MemberAsync("owner@example.com");
        var (intruder, _) = await MemberAsync("intruder@example.com");
        var (surveyId, _) = await PublishedAsync(ownerId);

        foreach (var path in new[] { "Edit", "Share", "Results", "Responses", "Preview", "export" })
            Assert.Equal(HttpStatusCode.NotFound, (await intruder.GetAsync($"/Me/Surveys/{surveyId}/{path}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.GetAsync($"/Me/api/surveys/{surveyId}/draft")).StatusCode);

        var (html, _) = await Html.GetFormAsync(intruder, "/Me/New"); // any page of their own, for a valid CSRF token
        var put = new HttpRequestMessage(HttpMethod.Put, $"/Me/api/surveys/{surveyId}/draft")
        {
            Content = JsonContent.Create(new { definition = JsonDocument.Parse(FormDefinition.Blank("en").ToJson()).RootElement, revision = (string?)null }),
        };
        put.Headers.Add("X-CSRF-TOKEN", Html.Antiforgery(html));
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.SendAsync(put)).StatusCode);
    }

    [Fact]
    public async Task Draft_saves_need_csrf_and_the_current_revision()
    {
        var (client, ownerId) = await MemberAsync("draft@example.com");
        var id = (await WithStoreAsync(s => s.CreateAsync(ownerId, FormDefinition.Blank("en"))))!.Value;
        var edit = await client.GetStringAsync($"/Me/Surveys/{id}/Edit");
        var csrf = WebUtility.HtmlDecode(CsrfRegex().Match(edit).Groups[1].Value);
        var draft = await client.GetFromJsonAsync<JsonElement>($"/Me/api/surveys/{id}/draft");
        var revision = draft.GetProperty("revision").GetString();

        HttpRequestMessage Put(string? rev, bool withCsrf)
        {
            var req = new HttpRequestMessage(HttpMethod.Put, $"/Me/api/surveys/{id}/draft") { Content = JsonContent.Create(new { definition = draft.GetProperty("definition"), revision = rev }) };
            if (withCsrf) req.Headers.Add("X-CSRF-TOKEN", csrf);
            return req;
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Put(revision, withCsrf: false))).StatusCode);
        var saved = await client.SendAsync(Put(revision, withCsrf: true));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Put(revision, withCsrf: true))).StatusCode); // stale: another tab won
    }

    // ---------- answering ----------

    [Fact]
    public async Task Branching_skips_sections_and_their_stale_answers()
    {
        var (_, ownerId) = await MemberAsync("branch@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);

        var res = await AnswerAsync(App.Browser(), pid, CatAnswers);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith($"/s/{pid}/done?r=", res.Headers.Location!.OriginalString);

        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormAnswers WHERE SurveyID = @surveyId AND QuestionKey = 'dog_name'", new { surveyId }));
        Assert.Equal("Tom", await App.ScalarAsync<string>("SELECT TextValue FROM FormAnswers WHERE SurveyID = @surveyId AND QuestionKey = 'cat_name'", new { surveyId }));
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT Score FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));

        var done = await App.Browser().GetStringAsync(res.Headers.Location!.OriginalString);
        Assert.Contains("score-ring", done);
    }

    [Fact]
    public async Task Missing_required_answer_on_the_path_is_refused()
    {
        var (_, ownerId) = await MemberAsync("required@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        var res = await AnswerAsync(App.Browser(), pid, ("a.pet", "dog"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
    }

    [Fact]
    public async Task Response_cap_holds_under_parallel_submissions()
    {
        var (_, ownerId) = await MemberAsync("cap@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        Assert.True(await WithStoreAsync(s => s.UpdateSettingsAsync(ownerId, surveyId, 3, null, false)));

        var clients = Enumerable.Range(0, 12).Select(_ => App.Browser()).ToArray();
        var forms = await Task.WhenAll(clients.Select(async c => (c, await Html.GetFormAsync(c, "/s/" + pid))));
        var posts = await Task.WhenAll(forms.Select(f =>
        {
            var token = FormTokenRegex().Match(f.Item2.Html).Groups[1].Value;
            return f.c.PostAsync("/s/" + pid, Html.Form([("__RequestVerificationToken", f.Item2.Token), ("token", token), ("started", "0"), .. CatAnswers]));
        }));

        Assert.Equal(3, posts.Count(p => p.StatusCode == HttpStatusCode.Redirect));
        Assert.Equal(3, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
        Assert.Equal(3, await App.ScalarAsync<int>("SELECT ResponseCount FROM Surveys WHERE SurveyID = @surveyId", new { surveyId }));
    }

    [Fact]
    public async Task Double_submit_is_recorded_once()
    {
        var (_, ownerId) = await MemberAsync("double@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        var client = App.Browser();
        var (html, af) = await Html.GetFormAsync(client, "/s/" + pid);
        var form = new List<(string, string)> { ("__RequestVerificationToken", af), ("token", FormTokenRegex().Match(html).Groups[1].Value), ("started", "0") };
        form.AddRange(CatAnswers);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.PostAsync("/s/" + pid, Html.Form(form.ToArray()))));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Redirect, r.StatusCode));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
    }

    [Fact]
    public async Task Browser_dedup_allows_one_response_per_browser()
    {
        var (_, ownerId) = await MemberAsync("dedup@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId, FormsRulesTests.BranchingJson.Replace("\"dedup\": \"none\"", "\"dedup\": \"browser\""));
        var client = App.Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(client, pid, CatAnswers)).StatusCode);
        var again = await client.GetStringAsync("/s/" + pid);
        Assert.DoesNotContain("name=\"token\"", again); // "already answered" instead of the form
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode); // another browser is fine
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
    }

    [Fact]
    public async Task Publishing_a_new_version_keeps_earlier_answers()
    {
        var (owner, ownerId) = await MemberAsync("versions@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode);

        // v2 drops the quiz question and adds a new one
        var v2 = FormDefinition.Parse(FormsRulesTests.BranchingJson);
        v2.Sections[2].Questions.RemoveAt(1);
        v2.Sections[2].Questions.Add(new FormQuestion { Key = "fav", Type = QuestionTypes.ShortText, Title = LocalizedText.Of("Favourite toy?") });
        var record = (await WithStoreAsync(s => s.GetAsync(ownerId, surveyId)))!;
        Assert.Equal(SaveOutcome.Saved, (await WithStoreAsync(s => s.SaveDraftAsync(ownerId, surveyId, v2.ToJson(), record.Revision))).Outcome);
        Assert.Equal(2, (await WithStoreAsync(s => s.PublishAsync(ownerId, surveyId))).Version);
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, ("a.pet", "cat"), ("a.cat_name", "Kit"), ("a.fav", "Ball"))).StatusCode);

        Assert.Equal("1,2", await App.ScalarAsync<string>("SELECT STRING_AGG(CAST(Version AS VARCHAR(5)), ',') WITHIN GROUP (ORDER BY Version) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
        var results = await owner.GetStringAsync($"/Me/Surveys/{surveyId}/Results");
        Assert.Contains("How many legs?", results); // retired question still reported
        Assert.Contains("Favourite toy?", results);
        var filtered = await owner.GetStringAsync($"/Me/Surveys/{surveyId}/Results?fq=pet&fo=cat");
        Assert.Contains("Tom", filtered);
        Assert.Contains("Ball", await owner.GetStringAsync($"/Me/Surveys/{surveyId}/Responses"));
        Assert.Equal(HttpStatusCode.NotFound, (await App.Browser().GetAsync($"/s/{pid}/live")).StatusCode); // results are private by default
        Assert.True(await WithStoreAsync(s => s.UpdateSettingsAsync(ownerId, surveyId, null, null, true)));
        var live = await App.Browser().GetStringAsync($"/s/{pid}/live");
        Assert.DoesNotContain("Tom", live); // public results never include free text
        var csv = await owner.GetStringAsync($"/Me/Surveys/{surveyId}/export");
        Assert.Contains("Tom", csv);
        Assert.Contains("Ball", csv);
    }

    [Fact]
    public async Task Closed_and_unknown_surveys_take_no_answers()
    {
        var (_, ownerId) = await MemberAsync("closed@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        var client = App.Browser();
        var (html, af) = await Html.GetFormAsync(client, "/s/" + pid);
        Assert.True(await WithStoreAsync(s => s.SetOpenAsync(ownerId, surveyId, false)));
        var late = await client.PostAsync("/s/" + pid, Html.Form([("__RequestVerificationToken", af), ("token", FormTokenRegex().Match(html).Groups[1].Value), ("started", "0"), .. CatAnswers]));
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses"));

        Assert.Equal(HttpStatusCode.NotFound, (await App.Browser().GetAsync("/s/zzzzzzzzzz")).StatusCode);
        var odd = await App.Browser().GetAsync("/s/%3Cscript%3E");
        Assert.True(odd.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone, odd.StatusCode.ToString());
    }

    [Fact]
    public async Task Survey_text_is_escaped_everywhere_it_is_shown()
    {
        var (owner, ownerId) = await MemberAsync("xss@example.com");
        const string evil = "<script>alert(1)</script> «مرحبا» </script><img src=x onerror=alert(2)>";
        var json = FormsRulesTests.BranchingJson.Replace("\"title\": { \"en\": \"Pets\" }", "\"title\": { \"en\": " + JsonSerializer.Serialize(evil) + " }")
                                                .Replace("Cat's name", "Cat's name \\\"quoted\\\" {{q:pet}}");
        var (surveyId, pid) = await PublishedAsync(ownerId, json);

        foreach (var page in new[] { await App.Browser().GetStringAsync("/s/" + pid), await owner.GetStringAsync($"/Me/Surveys/{surveyId}/Edit"), await owner.GetStringAsync("/Me") })
        {
            Assert.DoesNotContain("<script>alert", page);
            Assert.DoesNotContain("<img src=x", page);
            Assert.DoesNotContain("</script> «", page); // the builder's JSON island can't be closed early
        }
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, ("a.pet", "cat"), ("a.cat_name", "<b>Tom</b>"), ("a.legs", "l4"))).StatusCode);
        var results = await owner.GetStringAsync($"/Me/Surveys/{surveyId}/Results");
        Assert.DoesNotContain("<b>Tom</b>", results);
        Assert.Contains("&lt;b&gt;Tom&lt;/b&gt;", results);
    }

    [Fact]
    public async Task Reports_reach_the_moderator_who_can_suspend_the_survey()
    {
        var (_, ownerId) = await MemberAsync("reported@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        var anon = App.Browser();
        var (_, af) = await Html.GetFormAsync(anon, $"/s/{pid}/report");
        var report = await anon.PostAsync($"/s/{pid}/report", Html.Form(("__RequestVerificationToken", af), ("Reason", "phishing"), ("Details", "asks for bank PIN")));
        Assert.True(report.IsSuccessStatusCode || report.StatusCode == HttpStatusCode.Redirect);

        var admin = await LoggedInAdminAsync();
        var (page, af2) = await Html.GetFormAsync(admin, "/Admin/Platform");
        Assert.Contains("asks for bank PIN", page);
        var suspend = await admin.PostAsync("/Admin/Platform?handler=Suspend", Html.Form(("__RequestVerificationToken", af2), ("surveyId", surveyId.ToString()), ("suspend", "true")));
        Assert.Equal(HttpStatusCode.Redirect, suspend.StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await App.Browser().GetAsync("/s/" + pid)).StatusCode);
    }
}
