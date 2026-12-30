using System.Net;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Notifications;

namespace SurveySystem.Tests.Integration;

/// <summary>Attacks on the member flows, written as the attacker would try them.</summary>
public partial class PlatformTests
{
    [Fact]
    public async Task Reset_link_ignores_a_forged_host_header()
    {
        // Password-reset poisoning: the attacker asks for a reset of the victim's account with Host: evil.example,
        // hoping the e-mailed link points at their server and leaks the token when the victim clicks it.
        await MemberAsync("victim@example.com");
        var attacker = App.Browser();
        var (_, af) = await Html.GetFormAsync(attacker, "/Account/Forgot");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/Account/Forgot")
        {
            Content = Html.Form(("__RequestVerificationToken", af), ("Email", "victim@example.com")),
        };
        req.Headers.Host = "evil.example";
        req.Headers.Add("X-Forwarded-Host", "evil.example");
        await attacker.SendAsync(req);

        // The stored link has no host at all; Survey:PublicBaseUrl is prepended when the mail is sent.
        var link = await MailLinkAsync("victim@example.com", "password-reset");
        Assert.StartsWith("/Account/Reset?token=", link);
        Assert.DoesNotContain("evil", link);
        // The address of the site is added when the mail is written, from the settings and never from the request.
        await using var c = await App.DbAsync();
        var queued = await c.QuerySingleAsync<QueuedMessage>("""
            SELECT TOP 1 MessageID, MessageType, Payload, Attempts, CAST(DedupKey AS NVARCHAR(200)) AS DedupKey
              FROM dbo.OutboxMessages WHERE MessageType = 'password-reset' ORDER BY MessageID DESC
            """);
        Assert.Contains("https://survey.example.com" + link, App.Services.GetRequiredService<MailComposer>().Compose(queued).TextBody);
    }

    [Fact]
    public async Task Overlong_email_is_refused_not_truncated()
    {
        // Truncation attacks: a 300-character address must not be cut to fit the column and collide with another one.
        var client = App.Browser();
        var res = await RegisterAsync(client, new string('a', 290) + "@example.com");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode); // the form again, with a validation message
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
    }
}
