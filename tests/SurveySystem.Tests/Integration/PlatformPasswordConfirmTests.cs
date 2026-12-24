using System.Net;
using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>Every form that sets a new password asks for it twice, and a mismatch changes nothing.</summary>
public partial class PlatformTests
{
    [Fact]
    public async Task Sign_up_with_mismatched_passwords_is_refused_and_stores_nothing()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Register");
        var res = await client.PostAsync("/Account/Register", Html.Form(("__RequestVerificationToken", af), ("DisplayName", "Typo"),
            ("Email", "typo@example.com"), ("Password", Password), ("ConfirmPassword", Password + "x"), ("AcceptTerms", "true")));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("The two passwords don&#x27;t match.", await res.Content.ReadAsStringAsync());
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE Email = 'typo@example.com'"));
    }

    [Fact]
    public async Task Sign_up_page_asks_for_the_password_twice()
    {
        var html = await App.Browser().GetStringAsync("/Account/Register");
        Assert.Contains("id=\"ConfirmPassword\"", html);
        Assert.Contains("Confirm password", html);
    }

    [Fact]
    public async Task Password_reset_with_mismatched_passwords_keeps_the_old_password()
    {
        await MemberAsync("reset2@example.com");
        var anon = App.Browser();
        var (_, af) = await Html.GetFormAsync(anon, "/Account/Forgot");
        await anon.PostAsync("/Account/Forgot", Html.Form(("__RequestVerificationToken", af), ("Email", "reset2@example.com")));
        var link = await MailLinkAsync("reset2@example.com", "password-reset");
        var before = await App.ScalarAsync<string>("SELECT PasswordHash FROM Accounts WHERE Email = 'reset2@example.com'");

        var (_, af2) = await Html.GetFormAsync(anon, link);
        var res = await anon.PostAsync("/Account/Reset", Html.Form(("__RequestVerificationToken", af2), ("Token", TokenOf(link)),
            ("Password", "Another-Long-Phrase-77"), ("ConfirmPassword", "Another-Long-Phrase-78")));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("id=\"ConfirmPassword\"", await res.Content.ReadAsStringAsync()); // the token still works: the form is shown again
        Assert.Equal(before, await App.ScalarAsync<string>("SELECT PasswordHash FROM Accounts WHERE Email = 'reset2@example.com'"));
    }

    [Fact]
    public async Task Changing_the_password_with_a_mismatched_repeat_keeps_the_old_one()
    {
        var (client, _) = await MemberAsync("change@example.com");
        var before = await App.ScalarAsync<string>("SELECT PasswordHash FROM Accounts WHERE Email = 'change@example.com'");
        var (_, af) = await Html.GetFormAsync(client, "/Me/Settings");
        var res = await client.PostAsync("/Me/Settings?handler=Password", Html.Form(("__RequestVerificationToken", af),
            ("current", Password), ("next", "Another-Long-Phrase-77"), ("confirm", "Another-Long-Phrase-78")));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal(before, await App.ScalarAsync<string>("SELECT PasswordHash FROM Accounts WHERE Email = 'change@example.com'"));
    }
}
