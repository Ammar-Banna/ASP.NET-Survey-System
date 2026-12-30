using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>D-19: deleting a survey moves it to a 7-day trash with an immediate Undo; afterwards it is purged.</summary>
public partial class PlatformTests
{
    private static async Task<HttpResponseMessage> DeleteSurveyAsync(HttpClient client, int id)
    {
        var (_, af) = await Html.GetFormAsync(client, $"/Me/Surveys/{id}/Edit");
        return await client.PostAsync($"/Me/Surveys/{id}/Edit?handler=Delete", Html.Form(("__RequestVerificationToken", af)));
    }

    private static async Task<HttpResponseMessage> RestoreSurveyAsync(HttpClient client, int id)
    {
        var (_, af) = await Html.GetFormAsync(client, "/Me");
        return await client.PostAsync($"/Me?handler=Restore&id={id}", Html.Form(("__RequestVerificationToken", af)));
    }

    [Fact]
    public async Task Deleting_a_survey_moves_it_to_the_trash_and_offers_undo()
    {
        var (owner, ownerId) = await MemberAsync("trash@example.com");
        var (id, pid) = await PublishedAsync(ownerId);
        var respondent = App.Browser();
        Assert.Equal(HttpStatusCode.OK, (await respondent.GetAsync("/s/" + pid)).StatusCode);

        var res = await DeleteSurveyAsync(owner, id);
        Assert.Equal("/Me", res.Headers.Location!.OriginalString);
        var me = await owner.GetStringAsync("/Me");
        Assert.Contains("undo-notice", me);                           // Undo, right in the confirmation
        Assert.Matches($"action=\"[^\"]*(handler=Restore[^\"]*id={id}|id={id}[^\"]*handler=Restore)", me);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys WHERE SurveyID = @id AND DeletedAt IS NOT NULL", new { id }));

        // Gone for everyone else: the public link, and the owner's own pages.
        Assert.Equal(HttpStatusCode.NotFound, (await respondent.GetAsync("/s/" + pid)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/Me/Surveys/{id}/Edit")).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await RestoreSurveyAsync(owner, id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await respondent.GetAsync("/s/" + pid)).StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys WHERE DeletedAt IS NOT NULL"));
    }

    [Fact]
    public async Task Answers_already_on_screen_are_refused_once_the_survey_is_in_the_trash()
    {
        var (owner, ownerId) = await MemberAsync("trash2@example.com");
        var (id, pid) = await PublishedAsync(ownerId);
        var respondent = App.Browser();
        var (html, af) = await Html.GetFormAsync(respondent, "/s/" + pid);
        var token = FormTokenRegex().Match(html).Groups[1].Value;

        await DeleteSurveyAsync(owner, id);
        var fields = new List<(string, string)> { ("__RequestVerificationToken", af), ("token", token), ("started", "0") };
        fields.AddRange(CatAnswers);
        var res = await respondent.PostAsync("/s/" + pid, Html.Form(fields.ToArray()));

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses"));
    }

    [Fact]
    public async Task Trash_frees_a_slot_but_restore_respects_the_quota()
    {
        var (owner, ownerId) = await MemberAsync("quota-trash@example.com");
        var ids = new List<int>();
        for (var i = 0; i < 4; i++) ids.Add((await PublishedAsync(ownerId)).Id);

        await DeleteSurveyAsync(owner, ids[0]);
        ids.Add((await PublishedAsync(ownerId)).Id);                  // the trashed one no longer counts

        var res = await RestoreSurveyAsync(owner, ids[0]);
        Assert.Equal("/Me", res.Headers.Location!.OriginalString);
        Assert.Contains("Delete one first", await owner.GetStringAsync("/Me"));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys WHERE SurveyID = @id AND DeletedAt IS NOT NULL", new { id = ids[0] }));
    }

    [Fact]
    public async Task Someone_else_cannot_restore_or_see_my_trash()
    {
        var (owner, ownerId) = await MemberAsync("mine@example.com");
        var (id, _) = await PublishedAsync(ownerId);
        await DeleteSurveyAsync(owner, id);

        var (intruder, _) = await MemberAsync("intruder2@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await RestoreSurveyAsync(intruder, id)).StatusCode);
        Assert.DoesNotContain("trash-item", await intruder.GetStringAsync("/Me"));
    }

    [Fact]
    public async Task Unverified_accounts_are_deleted_after_the_configured_days()
    {
        await MemberAsync("grace@example.com");
        await App.ScalarAsync<int>("UPDATE Accounts SET EmailVerifiedAt = NULL, CreatedAt = DATEADD(DAY, -8, SYSUTCDATETIME()); SELECT 0");
        RetentionWorker Worker(int days) => ActivatorUtilities.CreateInstance<RetentionWorker>(App.Services,
            Microsoft.Extensions.Options.Options.Create(new PlatformOptions { UnverifiedAccountDays = days }));

        await Worker(10).RunOnceAsync(default);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE Email = 'grace@example.com'"));
        await Worker(7).RunOnceAsync(default);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE Email = 'grace@example.com'"));
    }

    [Fact]
    public async Task Answers_to_a_members_survey_do_not_expire()   // D-28: the privacy notice promises this
    {
        var (_, ownerId) = await MemberAsync("keeper@example.com");
        var (_, pid) = await PublishedAsync(ownerId);
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode);
        await App.ScalarAsync<int>("UPDATE FormResponses SET SubmittedAt = DATEADD(DAY, -1500, SYSUTCDATETIME()); SELECT 0");

        await App.Services.GetRequiredService<RetentionWorker>().RunOnceAsync(default);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses"));
    }

    [Fact]
    public async Task About_page_describes_the_platform_and_leads_to_the_demo()
    {
        var html = await App.Browser().GetStringAsync("/About");
        Assert.Contains("About this platform", html);
        Assert.Contains("href=\"/demo\"", html.Split("<main")[1].Split("</main>")[0]);
        Assert.DoesNotContain("/skills", html);
    }

    [Fact]
    public async Task Trash_is_purged_with_its_answers_after_7_days()
    {
        var (owner, ownerId) = await MemberAsync("purge@example.com");
        var (id, pid) = await PublishedAsync(ownerId);
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode);
        await DeleteSurveyAsync(owner, id);

        await App.Services.GetRequiredService<RetentionWorker>().RunOnceAsync(default);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys"));        // still restorable on day 6

        await App.ScalarAsync<int>("UPDATE Surveys SET DeletedAt = DATEADD(DAY, -8, SYSUTCDATETIME()); SELECT 0");
        await App.Services.GetRequiredService<RetentionWorker>().RunOnceAsync(default);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys"));
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM FormResponses"));
    }
}

public partial class PlatformTests
{
    [Fact]
    public async Task Results_warn_when_a_question_has_too_few_answers()
    {
        var (owner, ownerId) = await MemberAsync("honest@example.com");
        var (id, pid) = await PublishedAsync(ownerId);
        Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode);
        Assert.Contains("too few to draw conclusions", await owner.GetStringAsync($"/Me/Surveys/{id}/Results"));

        for (var i = 0; i < 4; i++) await AnswerAsync(App.Browser(), pid, CatAnswers);
        Assert.DoesNotContain("too few to draw conclusions", await owner.GetStringAsync($"/Me/Surveys/{id}/Results"));
    }
}

/// <summary>Hot lookups must seek their index: a scan waits on every row another request is still inserting.</summary>
public partial class PlatformTests
{
    private async Task<bool> CompletesWhileAnotherInsertIsOpenAsync(string insertSql, Func<Task> action)
    {
        await using var c = await App.DbAsync();
        await using var tx = c.BeginTransaction();
        await Dapper.SqlMapper.ExecuteAsync(c, insertSql, transaction: tx);
        var work = action();
        var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(5))) == work;
        tx.Rollback();
        await work;
        return finished;
    }

    [Fact]
    public async Task Opening_a_survey_does_not_wait_for_another_survey_being_created()
    {
        var (_, ownerId) = await MemberAsync("seek@example.com");
        var (_, pid) = await PublishedAsync(ownerId);
        var respondent = App.Browser();
        Assert.True(await CompletesWhileAnotherInsertIsOpenAsync(
            $"INSERT INTO dbo.Surveys (PublicId, OwnerID, Title, DraftJson) VALUES ('zzzzzzzzzz', {ownerId}, N'other', N'{{}}')",
            async () => Assert.Equal(HttpStatusCode.OK, (await respondent.GetAsync("/s/" + pid)).StatusCode)),
            "the public survey page scanned the Surveys table");
    }

    [Fact]
    public async Task Queuing_a_reset_mail_does_not_wait_for_other_mail_being_queued()
    {
        await MemberAsync("seek-reset@example.com");
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Forgot");
        Assert.True(await CompletesWhileAnotherInsertIsOpenAsync(
            "INSERT INTO dbo.OutboxMessages (MessageType, Payload, DedupKey) VALUES ('survey-confirmation', '{}', 'in-flight-2')",
            async () => await client.PostAsync("/Account/Forgot", Html.Form(("__RequestVerificationToken", af), ("Email", "seek-reset@example.com")))),
            "queuing account mail scanned the outbox");
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages WHERE MessageType = 'password-reset'"));
    }

    // SQL Server keeps the plan it made for the first call, when the tables were almost empty and a scan looked cheap.
    private async Task ForgetPlansAsync()
    {
        await using var c = await App.DbAsync();
        await Dapper.SqlMapper.ExecuteAsync(c, "ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE");
    }

    // Checking a foreign key by reading the whole parent table makes every answer wait for every other unfinished one.
    [Fact]
    public async Task Saving_an_answer_does_not_wait_for_an_answer_to_another_survey()
    {
        var (_, ownerId) = await MemberAsync("seek-answer@example.com");
        var (otherId, _) = await PublishedAsync(ownerId);
        var (_, pid) = await PublishedAsync(ownerId);
        await ForgetPlansAsync();
        await AnswerAsync(App.Browser(), pid, CatAnswers);
        Assert.True(await CompletesWhileAnotherInsertIsOpenAsync(
            $"INSERT INTO dbo.FormResponses (SurveyID, Version, SubmissionToken, Culture) VALUES ({otherId}, 1, NEWID(), 'en')",
            async () => Assert.Equal(HttpStatusCode.Redirect, (await AnswerAsync(App.Browser(), pid, CatAnswers)).StatusCode)),
            "saving an answer scanned the responses table");
    }
}
