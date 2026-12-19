using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Survey;

namespace SurveySystem.Tests.Integration;

public class SurveySubmissionTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    [Fact]
    public async Task Happy_path_stores_response_skills_and_outbox_atomically_then_redirects()
    {
        var client = App.Browser();
        var res = await SubmitAsync(client, skills: ["1", "3"]);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/Thanks", res.Headers.Location!.OriginalString);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT COUNT(*) FROM ResponseSkills"));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages WHERE Status = 0"));
        Assert.Equal("2026-12", await App.ScalarAsync<string>("SELECT ConsentVersion FROM SurveyResponses"));
    }

    [Fact]
    public async Task Replaying_the_same_form_is_idempotent()
    {
        var client = App.Browser();
        var (html, af) = await Html.GetFormAsync(client, "/skills");
        var token = Html.SubmissionToken(html);
        var fields = SurveyFields(token, af, skills: ["2"]);
        var first = await client.PostAsync("/skills", Html.Form(fields));
        var second = await client.PostAsync("/skills", Html.Form(fields)); // double click / refresh / client retry
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);   // same success for the user
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages")); // one e-mail, not two
    }

    [Fact]
    public async Task Concurrent_replays_of_one_token_create_exactly_one_row()
    {
        var client = App.Browser();
        var (html, af) = await Html.GetFormAsync(client, "/skills");
        var fields = SurveyFields(Html.SubmissionToken(html), af);
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => client.PostAsync("/skills", Html.Form(fields))));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Redirect, r.StatusCode));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
    }

    [Fact]
    public async Task Worst_day_500_concurrent_submissions_with_one_email_have_exactly_one_winner()
    {
        // Contended resource: "one response per e-mail". 500 different forms race for it at once.
        using var scope = App.Services.CreateScope();
        var tasks = Enumerable.Range(0, 500).Select(async i =>
        {
            using var s = App.Services.CreateScope();
            var survey = s.ServiceProvider.GetRequiredService<SurveyService>();
            return await survey.SubmitAsync(new SurveyInput
            {
                Email = i % 2 == 0 ? "race@example.com" : " RACE@example.com ", Consent = true, FullName = "Race Runner " + i,
                AgeId = 3, GenderId = 1, CountryId = 1, SkillIds = [1, 2], SubmissionToken = Guid.NewGuid().ToString(),
            }, "en", default);
        });
        var outcomes = await Task.WhenAll(tasks);
        Assert.Equal(1, outcomes.Count(o => o.Outcome == SubmitOutcome.Created));
        Assert.Equal(499, outcomes.Count(o => o.Outcome == SubmitOutcome.DuplicateEmail));
        Assert.All(outcomes.Where(o => o.Outcome == SubmitOutcome.DuplicateEmail), o => Assert.Equal("Error.Email.Duplicate", o.Errors!["Email"]));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT COUNT(*) FROM ResponseSkills"));   // loser rows rolled back fully
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages"));
    }

    [Fact]
    public async Task Duplicate_email_gets_a_clear_message_not_an_error_page()
    {
        var client = App.Browser();
        await SubmitAsync(client, email: "dup@example.com");
        var res = await SubmitAsync(App.Browser(), email: "DUP@example.com");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("already been used", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Under_18_is_not_stored_at_all()
    {
        var res = await SubmitAsync(App.Browser(), age: "1");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("only for people aged 18", await res.Content.ReadAsStringAsync());
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
    }

    [Fact]
    public async Task Missing_consent_is_rejected_with_fix_instructions()
    {
        var res = await SubmitAsync(App.Browser(), consent: false);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("Tick the box", await res.Content.ReadAsStringAsync());
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
    }

    [Fact]
    public async Task Unknown_lookup_ids_are_rejected()
    {
        var client = App.Browser();
        var (html, af) = await Html.GetFormAsync(client, "/skills");
        var f = SurveyFields(Html.SubmissionToken(html), af, country: "9999", skills: ["999"]);
        var res = await client.PostAsync("/skills", Html.Form(f));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
    }

    [Fact]
    public async Task Post_without_antiforgery_token_is_rejected()
    {
        var client = App.Browser();
        await client.GetAsync("/skills");
        var res = await client.PostAsync("/skills", Html.Form(("Input.Email", "x@example.com")));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
    }

    [Fact]
    public async Task Arabic_ui_renders_rtl_and_stores_culture()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/skills");
        var sw = await client.PostAsync("/culture", Html.Form(("__RequestVerificationToken", af), ("culture", "ar"), ("returnUrl", "/")));
        Assert.Equal(HttpStatusCode.Redirect, sw.StatusCode);
        var html = await client.GetStringAsync("/skills");
        Assert.Contains("dir=\"rtl\"", html);
        Assert.Contains("lang=\"ar\"", html);
        Assert.Contains("أخبرنا عن مهاراتك", html);
    }

    [Fact]
    public async Task Lookups_are_cached_with_single_flight_loading()
    {
        var lookups = App.Services.GetRequiredService<LookupService>();
        lookups.Invalidate();
        var misses = 0;
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (i, l) => { if (i.Name == "cache.requests") l.EnableMeasurementEvents(i); };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var t in tags) if (t.Key == "result" && (string?)t.Value == "miss") Interlocked.Increment(ref misses);
        });
        listener.Start();
        var all = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => lookups.GetAsync()));
        Assert.Equal(1, misses);                       // 100 concurrent callers → one DB load (no stampede)
        Assert.All(all, l => Assert.Same(all[0], l));
        Assert.Equal(6, all[0].Ages.Count);
    }
}
