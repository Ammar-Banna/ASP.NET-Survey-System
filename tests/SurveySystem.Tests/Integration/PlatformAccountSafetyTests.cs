using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Tests.Integration;

/// <summary>Who may end up owning an account, and what a stranger can do to one.</summary>
public partial class PlatformTests
{
    private const string OtherPassword = "Green-Lantern-Boat-77";

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient client, string email, string password)
    {
        var (_, af) = await Html.GetFormAsync(client, "/Account/Login");
        return await client.PostAsync("/Account/Login", Html.Form(("__RequestVerificationToken", af), ("Email", email), ("Password", password)));
    }

    [Fact]
    public async Task Nobody_can_prepare_an_account_for_somebody_elses_address()
    {
        await RegisterAsync(App.Browser(), "victim@example.com", OtherPassword); // the attacker, first
        var victim = App.Browser();
        await RegisterAsync(victim, "victim@example.com", Password);

        var verified = await VerifyAsync(victim, TokenOf(await MailLinkAsync("victim@example.com", "account-verify")));
        var choose = verified.Headers.Location!.OriginalString;
        Assert.StartsWith("/Account/Reset?token=", choose);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE EmailVerifiedAt IS NOT NULL"));

        var (html, af) = await Html.GetFormAsync(victim, choose);
        Assert.Contains("Choose the one you want to keep using", html);
        var saved = await victim.PostAsync("/Account/Reset", Html.Form(("__RequestVerificationToken", af), ("Token", TokenOf(choose)), ("Password", Password), ("ConfirmPassword", Password)));
        Assert.Equal("/Account/Login", saved.Headers.Location!.OriginalString);

        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(App.Browser(), "victim@example.com", Password)).StatusCode);
        Assert.NotEqual(HttpStatusCode.Redirect, (await SignInAsync(App.Browser(), "victim@example.com", OtherPassword)).StatusCode);
    }

    [Fact]
    public async Task Signing_up_twice_with_the_same_password_needs_no_extra_step()
    {
        var client = App.Browser();
        await RegisterAsync(client, "twice@example.com");
        await RegisterAsync(client, "twice@example.com");
        var verified = await VerifyAsync(client, TokenOf(await MailLinkAsync("twice@example.com", "account-verify")));
        Assert.Equal("/Me?welcome=1", verified.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_name_typed_at_sign_up_is_not_mailed_to_an_unconfirmed_address()
    {
        await RegisterAsync(App.Browser(), "stranger@example.com");
        Assert.DoesNotContain("Test Member", await App.ScalarAsync<string>("SELECT Payload FROM OutboxMessages WHERE MessageType = 'account-verify'"));
    }

    [Theory]
    [InlineData("Accounts", "AccountID")]
    [InlineData("AdminUsers", "UserID")]
    public async Task An_expired_lockout_starts_a_new_count(string table, string key)
    {
        if (table == "Accounts") await MemberAsync("locked@example.com");
        await App.ScalarAsync<int>($"UPDATE {table} SET FailedAccessCount = 5, LockoutEndUtc = DATEADD(MINUTE, -1, SYSUTCDATETIME()); SELECT 0");

        if (table == "Accounts") await SignInAsync(App.Browser(), "locked@example.com", "wrong-password-here");
        else
        {
            await using var scope = App.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AdminUserService>().PasswordSignInAsync(AppFactory.AdminUser, "wrong-password-here");
        }
        Assert.Equal(1, await App.ScalarAsync<int>($"SELECT TOP (1) FailedAccessCount FROM {table} ORDER BY {key}"));
        Assert.Equal(1, await App.ScalarAsync<int>($"SELECT COUNT(*) FROM {table} WHERE LockoutEndUtc IS NULL"));
    }

    [Fact]
    public async Task Signing_up_with_a_taken_address_costs_the_same_password_hash()
    {
        await MemberAsync("known@example.com");
        async Task<double> MedianAsync(Func<int, string> email)
        {
            var times = new List<double>();
            for (var i = 0; i < 7; i++)
            {
                await using var scope = App.Services.CreateAsyncScope();
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                await scope.ServiceProvider.GetRequiredService<AccountRegistration>().RegisterAsync(email(i), "Some One", Password, "en", "t");
                times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
            return times.Order().ElementAt(3);
        }
        var known = await MedianAsync(_ => "known@example.com");
        var fresh = await MedianAsync(i => $"fresh{i}@example.com");
        Assert.True(known > fresh * 0.4, $"known {known:0} ms, new {fresh:0} ms"); // it was 8 ms against 125 ms
    }

    [Fact]
    public async Task Saving_the_profile_keeps_the_keep_me_signed_in_choice()
    {
        await MemberAsync("stay@example.com");
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Login");
        await client.PostAsync("/Account/Login", Html.Form(("__RequestVerificationToken", af), ("Email", "stay@example.com"), ("Password", Password), ("Remember", "true")));

        var (_, af2) = await Html.GetFormAsync(client, "/Me/Settings");
        var saved = await client.PostAsync("/Me/Settings?handler=Profile", Html.Form(("__RequestVerificationToken", af2), ("displayName", "New Name")));
        var cookie = saved.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-auth=", StringComparison.Ordinal));
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase); // links in e-mails open signed in
    }

    [Fact]
    public async Task A_mistyped_two_factor_code_keeps_the_same_qr_code()
    {
        var (client, _) = await MemberAsync("otp@example.com");
        var (_, af) = await Html.GetFormAsync(client, "/Me/Settings");
        var start = await (await client.PostAsync("/Me/Settings?handler=StartTwoFactor", Html.Form(("__RequestVerificationToken", af)))).Content.ReadAsStringAsync();
        static string Qr(string html) => Regex.Match(html, "data:image/svg[^\"]+").Value;
        var token = WebUtility.HtmlDecode(FormTokenRegex().Match(start).Groups[1].Value);

        var res = await client.PostAsync("/Me/Settings?handler=ConfirmTwoFactor", Html.Form(("__RequestVerificationToken", Html.Antiforgery(start)), ("token", token), ("code", "000000")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.NotEmpty(Qr(start));
        Assert.Equal(Qr(start), Qr(await res.Content.ReadAsStringAsync()));
    }
}
