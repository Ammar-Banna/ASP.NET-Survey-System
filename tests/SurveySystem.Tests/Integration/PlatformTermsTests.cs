using System.Net;
using Dapper;
using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>Sign-up records which terms the member accepted, and refuses anyone who did not.</summary>
public partial class PlatformTests
{
    [Fact]
    public async Task Sign_up_without_accepting_the_terms_is_refused()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Register");
        var res = await client.PostAsync("/Account/Register", Html.Form(("__RequestVerificationToken", af),
            ("DisplayName", "No Terms"), ("Email", "noterms@example.com"), ("Password", Password), ("ConfirmPassword", Password)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("accept the terms", await res.Content.ReadAsStringAsync());
        await using var db = await App.DbAsync();
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Accounts WHERE Email = 'noterms@example.com'"));
    }

    [Fact]
    public async Task Sign_up_stores_the_accepted_terms_version()
    {
        var res = await RegisterAsync(App.Browser(), "terms@example.com");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);

        await using var db = await App.DbAsync();
        var row = await db.QuerySingleAsync<(string? Version, DateTime? At)>(
            "SELECT TermsVersion, TermsAcceptedAt FROM dbo.Accounts WHERE Email = 'terms@example.com'");
        Assert.Equal("2026-12", row.Version);
        Assert.NotNull(row.At);
    }

    [Fact]
    public async Task Terms_page_is_public_and_linked_from_sign_up()
    {
        var client = App.Browser();
        var terms = await client.GetAsync("/Terms");
        Assert.Equal(HttpStatusCode.OK, terms.StatusCode);
        Assert.Contains("Terms of use", await terms.Content.ReadAsStringAsync());
        var register = await client.GetStringAsync("/Account/Register");
        Assert.Contains("href=\"/Terms\"", register);
        Assert.Contains("id=\"AcceptTerms\"", register);
    }
}
