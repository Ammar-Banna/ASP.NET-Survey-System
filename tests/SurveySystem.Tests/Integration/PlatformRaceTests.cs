using System.Net;
using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>Worst-day races on contended operations: many requests for the same thing at the same moment.</summary>
public partial class PlatformTests
{
    [Fact]
    public async Task Parallel_sign_ups_with_one_address_create_one_account_and_answer_alike()
    {
        var clients = Enumerable.Range(0, 30).Select(_ => App.Browser()).ToArray();
        var forms = await Task.WhenAll(clients.Select(async c => (c, (await Html.GetFormAsync(c, "/Account/Register")).Token)));
        var results = await Task.WhenAll(forms.Select(f => f.c.PostAsync("/Account/Register", Html.Form(
            ("__RequestVerificationToken", f.Token), ("DisplayName", "Race Runner"), ("Email", "race@example.com"), ("Password", Password), ("ConfirmPassword", Password), ("AcceptTerms", "true")))));

        // Every caller sees the same answer, so the race reveals nothing about who won.
        Assert.All(results, r => Assert.Equal("/Account/CheckEmail", r.Headers.Location?.OriginalString));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE EmailNormalized = 'race@example.com'"));
    }

    [Fact]
    public async Task A_verification_link_used_in_parallel_works_once()
    {
        await RegisterAsync(App.Browser(), "twice@example.com");
        var token = TokenOf(await MailLinkAsync("twice@example.com", "account-verify"));
        var clients = Enumerable.Range(0, 10).Select(_ => App.Browser()).ToArray();
        var forms = await Task.WhenAll(clients.Select(async c => (c, (await Html.GetFormAsync(c, "/Account/Verify?token=" + Uri.EscapeDataString(token))).Token)));
        var results = await Task.WhenAll(forms.Select(f => f.c.PostAsync("/Account/Verify", Html.Form(("__RequestVerificationToken", f.Token), ("token", token)))));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Redirect));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM AccountTokens WHERE UsedAt IS NOT NULL"));
    }

    [Fact]
    public async Task A_reset_link_used_in_parallel_sets_one_password()
    {
        await MemberAsync("parallel-reset@example.com");
        var anon = App.Browser();
        var (_, af) = await Html.GetFormAsync(anon, "/Account/Forgot");
        await anon.PostAsync("/Account/Forgot", Html.Form(("__RequestVerificationToken", af), ("Email", "parallel-reset@example.com")));
        var link = await MailLinkAsync("parallel-reset@example.com", "password-reset");

        var clients = Enumerable.Range(0, 10).Select(_ => App.Browser()).ToArray();
        var forms = await Task.WhenAll(clients.Select(async c => (c, (await Html.GetFormAsync(c, link)).Token)));
        var results = await Task.WhenAll(forms.Select((f, i) => f.c.PostAsync("/Account/Reset", Html.Form(
            ("__RequestVerificationToken", f.Token), ("Token", TokenOf(link)), ("Password", $"Brand-New-Phrase-{i:00}x"), ("ConfirmPassword", $"Brand-New-Phrase-{i:00}x")))));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Redirect));
    }

    [Fact]
    public async Task Closing_a_survey_during_a_burst_of_answers_keeps_the_count_exact()
    {
        var (_, ownerId) = await MemberAsync("closing@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        var clients = Enumerable.Range(0, 20).Select(_ => App.Browser()).ToArray();
        var forms = await Task.WhenAll(clients.Select(async c => (c, await Html.GetFormAsync(c, "/s/" + pid))));

        var posts = forms.Select(f => f.c.PostAsync("/s/" + pid, Html.Form([("__RequestVerificationToken", f.Item2.Token),
            ("token", FormTokenRegex().Match(f.Item2.Html).Groups[1].Value), ("started", "0"), .. CatAnswers]))).ToList();
        var close = WithStoreAsync(s => s.SetOpenAsync(ownerId, surveyId, false));
        var results = await Task.WhenAll(posts);
        Assert.True(await close);

        var accepted = results.Count(r => r.StatusCode == HttpStatusCode.Redirect);
        Assert.Equal(accepted, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
        Assert.Equal(accepted, await App.ScalarAsync<int>("SELECT ResponseCount FROM Surveys WHERE SurveyID = @surveyId", new { surveyId }));

        // And nothing gets in afterwards.
        var late = App.Browser();
        var (lateHtml, lateAf) = await Html.GetFormAsync(late, "/s/" + pid);
        var after = await late.PostAsync("/s/" + pid, Html.Form([("__RequestVerificationToken", lateAf),
            ("token", FormTokenRegex().Match(lateHtml).Groups[1].Value), ("started", "0"), .. CatAnswers]));
        Assert.NotEqual(HttpStatusCode.Redirect, after.StatusCode);
        Assert.Equal(accepted, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));
    }
}
