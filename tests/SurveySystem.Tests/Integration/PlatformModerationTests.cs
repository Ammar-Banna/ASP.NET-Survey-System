using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Tests.Integration;

/// <summary>Taking surveys and accounts down, and what comes back afterwards.</summary>
public partial class PlatformTests
{
    [Fact]
    public async Task Re_enabling_an_account_does_not_bring_back_a_survey_suspended_for_abuse()
    {
        var (_, owner) = await MemberAsync("abuse@example.com");
        var (bad, _) = await PublishedAsync(owner);
        var (good, _) = await PublishedAsync(owner);
        await using var scope = App.Services.CreateAsyncScope();
        var moderation = scope.ServiceProvider.GetRequiredService<PlatformAdmin>();
        await moderation.SetSuspendedAsync(bad, true);
        await moderation.SetDisabledAsync(owner, true);
        await moderation.SetDisabledAsync(owner, false);

        Task<byte> Status(int id) => App.ScalarAsync<byte>("SELECT Status FROM Surveys WHERE SurveyID = @id", new { id });
        Assert.Equal(SurveyStatus.Suspended, await Status(bad));
        Assert.Equal(SurveyStatus.Closed, await Status(good));

        var admin = await LoggedInAdminAsync();
        var (html, af) = await Html.GetFormAsync(admin, "/Admin/Platform");
        Assert.Contains("Restore survey", html);
        await admin.PostAsync("/Admin/Platform?handler=Suspend", Html.Form(("__RequestVerificationToken", af), ("surveyId", bad.ToString()), ("suspend", "false")));
        Assert.Equal(SurveyStatus.Closed, await Status(bad));
    }

    [Fact]
    public async Task A_report_without_a_reason_is_asked_for_one()
    {
        var (_, owner) = await MemberAsync("reported@example.com");
        var (_, pid) = await PublishedAsync(owner);
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, $"/s/{pid}/report");
        var res = await client.PostAsync($"/s/{pid}/report", Html.Form(("__RequestVerificationToken", af), ("Details", "bad 👎")));
        var html = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("Choose a reason.", html);
        Assert.Contains("bad 👎", WebUtility.HtmlDecode(html)); // what was typed is kept
    }

    [Fact]
    public async Task Reopening_after_the_closing_date_says_what_still_blocks_answers()
    {
        var (client, owner) = await MemberAsync("dates@example.com");
        var (id, _) = await PublishedAsync(owner);
        await WithStoreAsync(s => s.UpdateSettingsAsync(owner, id, null, DateTime.UtcNow.AddDays(-1), false));
        var (_, af) = await Html.GetFormAsync(client, $"/Me/Surveys/{id}/Share");
        await client.PostAsync($"/Me/Surveys/{id}/Share?handler=Toggle", Html.Form(("__RequestVerificationToken", af), ("open", "true")));
        var html = await client.GetStringAsync($"/Me/Surveys/{id}/Share");
        Assert.Contains("still stops new answers", html);
        Assert.Contains("Closing date passed", html);
        Assert.DoesNotContain("Responses are open again", html);
    }

    [Fact]
    public async Task Unreadable_limits_keep_the_old_ones()
    {
        var (client, owner) = await MemberAsync("limits@example.com");
        var (id, _) = await PublishedAsync(owner);
        await WithStoreAsync(s => s.UpdateSettingsAsync(owner, id, 50, null, false));
        var (_, af) = await Html.GetFormAsync(client, $"/Me/Surveys/{id}/Share");
        await client.PostAsync($"/Me/Surveys/{id}/Share?handler=Settings", Html.Form(("__RequestVerificationToken", af), ("maxResponses", "many"), ("offset", "0")));
        Assert.Equal(50, await App.ScalarAsync<int>("SELECT MaxResponses FROM Surveys WHERE SurveyID = @id", new { id }));
    }

    [Theory]
    [InlineData("""["ar"]""", null, "ar")]
    [InlineData("""["ar"]""", "en", "en")]      // the visitor's own choice wins
    [InlineData("""["ar","en"]""", null, "en")] // both languages: the site default
    public async Task An_arabic_only_survey_opens_in_arabic(string languages, string? cookie, string expected)
    {
        var (_, owner) = await MemberAsync("lang@example.com");
        var (_, pid) = await PublishedAsync(owner, $$"""
            {"v":1,"primary":"ar","languages":{{languages}},"title":{"ar":"رأيك"},"settings":{},
             "sections":[{"key":"s1","questions":[{"key":"q1","type":"short_text","title":{"ar":"اكتب"} }]}]}
            """);
        var client = App.Browser();
        if (cookie is not null) client.DefaultRequestHeaders.Add("Cookie", $".AspNetCore.Culture=c%3D{cookie}%7Cuic%3D{cookie}");
        Assert.Contains($"<html lang=\"{expected}\"", await client.GetStringAsync("/s/" + pid));
    }

    [Fact]
    public async Task Search_engines_find_the_site_files()
    {
        var client = App.Browser();
        Assert.Contains("Disallow: /Admin", await client.GetStringAsync("/robots.txt"));
        Assert.Contains("/About</loc>", await client.GetStringAsync("/sitemap.xml"));
    }
}

public sealed class GeneralLimitTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    protected override IDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["RateLimiting:Enabled"] = "true", ["RateLimiting:GeneralPerMinute"] = "3" };

    [Fact]
    public async Task Too_many_requests_shows_a_page_not_a_blank_screen()
    {
        var client = App.Browser();
        HttpResponseMessage last = null!;
        for (var i = 0; i < 6; i++) last = await client.GetAsync("/About");
        Assert.Equal(HttpStatusCode.TooManyRequests, last.StatusCode);
        Assert.Contains("Too many attempts", await last.Content.ReadAsStringAsync());
    }
}
