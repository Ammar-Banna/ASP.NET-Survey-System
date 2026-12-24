using System.Net;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>Turnstile on sign-up, with Cloudflare's verification endpoint replaced by a fake.</summary>
public class CaptchaTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    private static readonly FakeCloudflare Cloudflare = new();

    protected override IDictionary<string, string?>? Overrides => new Dictionary<string, string?>
    {
        ["Captcha:SiteKey"] = "test-site-key",
        ["Captcha:SecretKey"] = "test-secret",
    };

    protected override Action<IServiceCollection>? Services => s =>
        s.AddHttpClient("turnstile").ConfigurePrimaryHttpMessageHandler(() => Cloudflare);

    private sealed class FakeCloudflare : HttpMessageHandler
    {
        public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = await request.Content!.ReadAsStringAsync(ct);
            var ok = LastBody.Contains("response=good-token");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ok ? "{\"success\":true}" : "{\"success\":false}") };
        }
    }

    private async Task<HttpResponseMessage> RegisterAsync(string email, string? token)
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Register");
        var fields = new List<(string, string)> { ("__RequestVerificationToken", af), ("DisplayName", "Real Person"), ("Email", email), ("Password", "Purple-Monkey-Dish-42"), ("ConfirmPassword", "Purple-Monkey-Dish-42"), ("AcceptTerms", "true") };
        if (token is not null) fields.Add(("cf-turnstile-response", token));
        return await client.PostAsync("/Account/Register", Html.Form(fields.ToArray()));
    }

    [Fact]
    public async Task Sign_up_page_loads_the_widget_and_allows_only_cloudflare_in_its_policy()
    {
        var res = await App.Browser().GetAsync("/Account/Register");
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("class=\"cf-turnstile\" data-sitekey=\"test-site-key\"", html);
        Assert.Contains("https://challenges.cloudflare.com/turnstile/v0/api.js", html);
        var csp = res.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self' https://challenges.cloudflare.com;", csp);
        Assert.Contains("frame-src 'self' https://challenges.cloudflare.com;", csp);

        // Every other page keeps the strict policy.
        var home = (await App.Browser().GetAsync("/")).Headers.GetValues("Content-Security-Policy").Single();
        Assert.DoesNotContain("cloudflare", home);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("bad-token")]
    public async Task Sign_up_without_a_passed_check_creates_nothing(string? token)
    {
        var res = await RegisterAsync("bot@example.com", token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
    }

    [Fact]
    public async Task Sign_up_with_a_passed_check_works_and_sends_the_secret_server_side()
    {
        var res = await RegisterAsync("person@example.com", "good-token");
        Assert.Equal("/Account/CheckEmail", res.Headers.Location?.OriginalString);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
        Assert.Contains("secret=test-secret", Cloudflare.LastBody);
    }
}

/// <summary>When Cloudflare cannot be reached, sign-up fails closed.</summary>
public class CaptchaOutageTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    protected override IDictionary<string, string?>? Overrides => new Dictionary<string, string?>
    {
        ["Captcha:SiteKey"] = "k", ["Captcha:SecretKey"] = "s",
    };

    protected override Action<IServiceCollection>? Services => s =>
        s.AddHttpClient("turnstile").ConfigurePrimaryHttpMessageHandler(() => new Unreachable());

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("unreachable");
    }

    [Fact]
    public async Task Sign_up_is_refused_with_a_retry_message_while_cloudflare_is_down()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Register");
        var res = await client.PostAsync("/Account/Register", Html.Form(("__RequestVerificationToken", af), ("DisplayName", "Real Person"),
            ("Email", "p@example.com"), ("Password", "Purple-Monkey-Dish-42"), ("ConfirmPassword", "Purple-Monkey-Dish-42"), ("AcceptTerms", "true"), ("cf-turnstile-response", "any")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("try again", await res.Content.ReadAsStringAsync());
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts"));
    }
}
