using System.Net;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Tests.Integration;

public class AdminSecurityTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    [Theory]
    [InlineData("/Admin")]
    [InlineData("/Admin/Security")]
    [InlineData("/Admin/Outbox")]
    [InlineData("/Admin/Export")]
    [InlineData("/Admin/Edit/1")]
    public async Task Admin_pages_require_sign_in(string url)
    {
        var res = await App.Browser().GetAsync(url);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("/Admin/Login?ReturnUrl=", res.Headers.Location!.OriginalString);
    }

    private HttpClient PlainHttp() => App.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://survey.test"),
    });

    [Theory]
    [InlineData("/")]
    [InlineData("/Account/Login?ReturnUrl=%2FMe")]
    public async Task Plain_http_is_redirected_to_https_instead_of_failing(string url)
    {
        // Secure-only cookies cannot work over http; answering 500 (antiforgery refuses) hid that.
        var res = await PlainHttp().GetAsync(url);
        Assert.Equal(HttpStatusCode.PermanentRedirect, res.StatusCode);
        Assert.Equal("https://survey.test" + url, res.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Health_probes_still_answer_over_plain_http()
    {
        // Container and load-balancer health checks call http://localhost directly.
        var res = await PlainHttp().GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        // The answer names the running release so a deploy can be confirmed from outside.
        Assert.Contains("\"version\":", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Passwords_are_hashed_never_stored_in_plain_text()
    {
        var hash = await App.ScalarAsync<string>("SELECT PasswordHash FROM AdminUsers");
        Assert.DoesNotContain(AppFactory.AdminPassword, hash);
        Assert.True(hash.Length > 60);
    }

    [Fact]
    public async Task Login_succeeds_and_failure_message_does_not_reveal_which_part_was_wrong()
    {
        var client = await LoggedInAdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Admin")).StatusCode);

        var anon = App.Browser();
        var (_, af) = await Html.GetFormAsync(anon, "/Admin/Login");
        var unknownUser = await anon.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", "nobody"), ("Password", "whatever-123456")));
        var wrongPass = await anon.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", "admin"), ("Password", "wrong-password-1")));
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPass.StatusCode);
        string Msg(string h) => h[h.IndexOf("notice-danger", StringComparison.Ordinal)..][..300];
        Assert.Equal(Msg(await unknownUser.Content.ReadAsStringAsync()), Msg(await wrongPass.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Account_locks_after_5_failures_even_for_the_right_password_then_unlocks_via_cli_service()
    {
        var anon = App.Browser();
        var (_, af) = await Html.GetFormAsync(anon, "/Admin/Login");
        for (var i = 0; i < 5; i++)
            await anon.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", "admin"), ("Password", "wrong-password-" + i)));
        var correct = await anon.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", "admin"), ("Password", AppFactory.AdminPassword)));
        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);

        using var scope = App.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AdminUserService>().AdminResetAsync("admin", unlock: true, resetTwoFactor: false);
        await LoggedInAdminAsync();
    }

    [Fact]
    public async Task Concurrent_failed_logins_are_all_counted_atomically()
    {
        using var scope = App.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AdminUserService>();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            using var s = App.Services.CreateScope();
            await s.ServiceProvider.GetRequiredService<AdminUserService>().PasswordSignInAsync("admin", "bad-password-xyz");
        }));
        // Every attempt that passed the lockout check was counted (no lost updates); once locked, the rest were refused.
        var count = await App.ScalarAsync<int>("SELECT FailedAccessCount FROM AdminUsers");
        Assert.InRange(count, 5, 20);
        Assert.NotNull(await App.ScalarAsync<DateTime?>("SELECT LockoutEndUtc FROM AdminUsers"));
        Assert.Equal(LoginOutcome.Failed, (await users.PasswordSignInAsync("admin", AppFactory.AdminPassword)).Outcome);
    }

    [Fact]
    public async Task Two_factor_is_required_and_codes_cannot_be_replayed()
    {
        using var scope = App.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AdminUserService>();
        var secret = Totp.NewSecret();
        var id = await App.ScalarAsync<int>("SELECT UserID FROM AdminUsers");
        // enrol with the previous step's code so the current step is still unused
        var now = DateTimeOffset.UtcNow;
        Assert.True(await users.EnableTwoFactorAsync(id, secret, Totp.Code(secret, Totp.CurrentStep(now) - 1)));

        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Admin/Login");
        var res = await client.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", "admin"), ("Password", AppFactory.AdminPassword)));
        Assert.Equal("/Admin/TwoFactor", res.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/Admin")).StatusCode); // not signed in yet

        var code = Totp.Code(secret, Totp.CurrentStep(DateTimeOffset.UtcNow));
        var (_, af2) = await Html.GetFormAsync(client, "/Admin/TwoFactor");
        var ok = await client.PostAsync("/Admin/TwoFactor", Html.Form(("__RequestVerificationToken", af2), ("Code", code)));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Admin")).StatusCode);

        // Replay: an attacker who observed the code tries it again in the same 30 s window.
        var attacker = App.Browser();
        var (_, af3) = await Html.GetFormAsync(attacker, "/Admin/Login");
        await attacker.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af3), ("UserName", "admin"), ("Password", AppFactory.AdminPassword)));
        var (_, af4) = await Html.GetFormAsync(attacker, "/Admin/TwoFactor");
        var replay = await attacker.PostAsync("/Admin/TwoFactor", Html.Form(("__RequestVerificationToken", af4), ("Code", code)));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
    }

    [Fact]
    public async Task Changing_password_signs_out_other_sessions()
    {
        var a = await LoggedInAdminAsync();
        var b = await LoggedInAdminAsync();
        var (_, af) = await Html.GetFormAsync(a, "/Admin/Security");
        var res = await a.PostAsync("/Admin/Security?handler=Password", Html.Form(("__RequestVerificationToken", af),
            ("current", AppFactory.AdminPassword), ("next", "A-brand-new-passphrase-77"), ("confirm", "A-brand-new-passphrase-77")));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/Admin")).StatusCode);       // this session re-issued
        Assert.Equal(HttpStatusCode.Redirect, (await b.GetAsync("/Admin")).StatusCode); // other session revoked
    }

    [Fact]
    public async Task Stored_xss_in_a_response_is_rendered_inert_in_the_dashboard()
    {
        await using (var c = await App.DbAsync())
        {
            // bypasses input validation on purpose: proves output encoding alone is sufficient
            await c.ExecuteAsync("""
                INSERT INTO SurveyResponses (Email, EmailNormalized, FullName, AgeID, GenderID, CountryID, SubmissionToken, ConsentVersion, ConsentAt)
                VALUES (N'x"><img src=x onerror=alert(1)>@e.com', N'xss@e.com', N'<script>alert(1)</script>', 2, 1, 1, NEWID(), 't', SYSUTCDATETIME())
                """);
        }
        var admin = await LoggedInAdminAsync();
        var html = await admin.GetStringAsync("/Admin");
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.DoesNotContain("<img src=x onerror", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }

    [Fact]
    public async Task Edit_uses_optimistic_concurrency()
    {
        await SubmitAsync(App.Browser(), email: "edit@example.com");
        var id = await App.ScalarAsync<int>("SELECT ResponseID FROM SurveyResponses");
        var a = await LoggedInAdminAsync();
        var formA = await a.GetStringAsync($"/Admin/Edit/{id}");
        var rv = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(formA, "name=\"RowVersion\" value=\"([^\"]+)\"").Groups[1].Value);
        var af = Html.Antiforgery(formA);
        var first = await a.PostAsync($"/Admin/Edit/{id}", Html.Form(("__RequestVerificationToken", af), ("RowVersion", rv), ("FullName", "First Editor"), ("Email", "edit@example.com")));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        var stale = await a.PostAsync($"/Admin/Edit/{id}", Html.Form(("__RequestVerificationToken", af), ("RowVersion", rv), ("FullName", "Second Editor"), ("Email", "edit@example.com")));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("First Editor", await App.ScalarAsync<string>("SELECT FullName FROM SurveyResponses"));
    }

    [Fact]
    public async Task Delete_is_atomic_and_idempotent_under_concurrency()
    {
        await SubmitAsync(App.Browser(), email: "del@example.com", skills: ["1", "2", "3"]);
        var id = await App.ScalarAsync<int>("SELECT ResponseID FROM SurveyResponses");
        var admin = await LoggedInAdminAsync();
        var af = Html.Antiforgery(await admin.GetStringAsync($"/Admin/Delete/{id}"));
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => admin.PostAsync($"/Admin/Delete/{id}", Html.Form(("__RequestVerificationToken", af)))));
        Assert.All(results, r => Assert.Equal(HttpStatusCode.Redirect, r.StatusCode)); // no 500s
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM ResponseSkills"));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM AuditEvents WHERE Action = 'response-delete'"));
    }

    [Fact]
    public async Task Csv_export_escapes_formulas_and_includes_bom()
    {
        await using (var c = await App.DbAsync())
            await c.ExecuteAsync("INSERT INTO SurveyResponses (Email, EmailNormalized, FullName, AgeID, GenderID, CountryID, SubmissionToken, ConsentVersion, ConsentAt) VALUES ('f@e.com','f@e.com',N'=cmd|''/C calc''!A0',2,1,1,NEWID(),'t',SYSUTCDATETIME())");
        var admin = await LoggedInAdminAsync();
        var res = await admin.GetAsync("/Admin/Export");
        var bytes = await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"'=cmd", text);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM AuditEvents WHERE Action = 'export'"));
    }

    [Fact]
    public async Task Search_is_tolerant_of_arabic_variants_and_treats_wildcards_literally()
    {
        await SubmitAsync(App.Browser(), email: "ib@example.com", name: "إبراهيم العتيبة");
        await SubmitAsync(App.Browser(), email: "other@example.com", name: "Omar Khan");
        var admin = await LoggedInAdminAsync();
        Assert.Contains("ib@example.com", await admin.GetStringAsync("/Admin?q=" + Uri.EscapeDataString("ابراهيم العتيبه")));
        var wildcard = await admin.GetStringAsync("/Admin?q=%25");
        Assert.DoesNotContain("other@example.com", wildcard);
    }

    [Fact]
    public async Task Search_ignores_harakat_accents_and_case_and_matches_email_fragments()
    {
        await SubmitAsync(App.Browser(), email: "m1@example.com", name: "مُحَمَّد الشَّمري");
        await SubmitAsync(App.Browser(), email: "j1@example.com", name: "José Müller");
        await SubmitAsync(App.Browser(), email: "Lina.Unique@Example.com", name: "Lina Haddad");
        var admin = await LoggedInAdminAsync();
        async Task<string> Find(string q) => await admin.GetStringAsync("/Admin?handler=Rows&q=" + Uri.EscapeDataString(q));
        Assert.Contains("m1@example.com", await Find("محمد"));        // stored with harakat, typed without
        Assert.Contains("m1@example.com", await Find("مُحمّد"));      // typed with some harakat
        Assert.Contains("j1@example.com", await Find("JOSE MULLER")); // case + accents
        Assert.Contains("j1@example.com", await Find("josé"));
        Assert.Contains("Lina Haddad", await Find("UNIQUE@EXAMPLE"));
        Assert.DoesNotContain("j1@example.com", await Find("محمد"));
    }

    [Fact]
    public async Task Culture_switch_refuses_open_redirects()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/About");
        foreach (var target in new[] { "//evil.example", "/\\evil.example", "https://evil.example" })
        {
            var res = await client.PostAsync("/culture", Html.Form(("__RequestVerificationToken", af), ("culture", "ar"), ("returnUrl", target)));
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal("/", res.Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task Security_headers_and_no_store_on_pages()
    {
        var res = await App.Browser().GetAsync("/");
        Assert.Contains("frame-ancestors 'none'", res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("script-src 'self'", res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("no-store", res.Headers.CacheControl!.ToString());
        Assert.False(res.Headers.Contains("Server"));
        Assert.Contains(res.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-af=") && c.Contains("secure") && c.Contains("samesite=strict"));
    }

    [Fact]
    public async Task Errors_never_leak_exception_details()
    {
        var res = await App.Browser().GetAsync("/Status/500");
        var html = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Exception", html);
        Assert.DoesNotContain("SqlClient", html);
    }

    [Fact]
    public async Task Health_and_metrics_endpoints()
    {
        var client = App.Browser();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal("Healthy", await client.GetStringAsync("/health/ready"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/metrics")).StatusCode); // no token configured → hidden
    }
}
