using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>Capacity guards: a nearly full database, and results shared by many screens.</summary>
public partial class PlatformTests
{
    [Fact]
    public async Task A_nearly_full_database_refuses_new_surveys_and_answers_but_keeps_the_rest()
    {
        var (owner, ownerId) = await MemberAsync("storage@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode);

        // Someone opened the form before the database filled up, and submits afterwards.
        var early = App.Browser();
        var (earlyHtml, earlyAf) = await Html.GetFormAsync(early, "/s/" + pid);

        // The host limit drops below what the database already uses (any real database is over 1 MB).
        App.Services.GetRequiredService<IOptions<PlatformOptions>>().Value.StorageLimitMb = 1;

        var page = await App.Browser().GetStringAsync("/s/" + pid);
        Assert.DoesNotContain("name=\"token\"", page); // the form is not offered
        var late = await early.PostAsync("/s/" + pid, Html.Form([("__RequestVerificationToken", earlyAf),
            ("token", FormTokenRegex().Match(earlyHtml).Groups[1].Value), ("started", "0"), .. CatAnswers]));
        Assert.NotEqual(HttpStatusCode.Redirect, late.StatusCode);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses WHERE SurveyID = @surveyId", new { surveyId }));

        var (newHtml, af) = await Html.GetFormAsync(owner, "/Me/New");
        Assert.Contains("almost out of storage", newHtml);
        await owner.PostAsync("/Me/New", Html.Form(("__RequestVerificationToken", af), ("template", "")));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys WHERE OwnerID = @ownerId", new { ownerId }));

        // Reading, exporting and signing in still work.
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/Me/Surveys/{surveyId}/Results")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/Me/Surveys/{surveyId}/export")).StatusCode);
        var admin = await LoggedInAdminAsync();
        Assert.Contains("full", await admin.GetStringAsync("/Admin/Platform"));
    }

    [Fact]
    public async Task Results_are_computed_once_per_interval_for_everyone()
    {
        var (_, ownerId) = await MemberAsync("cache@example.com");
        var (surveyId, pid) = await PublishedAsync(ownerId);
        await AnswerAsync(App.Browser(), pid, CatAnswers);
        App.Services.GetRequiredService<IOptions<CachingOptions>>().Value.ResultsTtlSeconds = 60;

        using var scope = App.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<SurveyStore>();
        var results = scope.ServiceProvider.GetRequiredService<ResultsService>();
        var survey = (await store.GetAsync(ownerId, surveyId))!;

        var burst = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => results.GetAsync(survey, "en", null, null, default)));
        Assert.All(burst, r => Assert.Same(burst[0], r)); // one computation shared by all twenty callers

        await AnswerAsync(App.Browser(), pid, CatAnswers);
        Assert.Equal(1, (await results.GetAsync(survey, "en", null, null, default)).Responses); // inside the interval: cached
        Assert.Equal(2, (await results.GetAsync(survey, "ar", null, null, default)).Responses); // another culture is its own entry
    }
}
