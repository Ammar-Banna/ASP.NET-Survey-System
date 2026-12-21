using Microsoft.Extensions.Configuration;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Unit;

public class StartupChecksTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values)
    {
        var all = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Survey"] = "Server=db;Database=x",
            ["Survey:PublicBaseUrl"] = "https://surveys.example.org",
            ["Email:Provider"] = "Log",
            ["Security:CookieSecure"] = "Always",
        };
        foreach (var (k, v) in values) all[k] = v;
        return new ConfigurationBuilder().AddInMemoryCollection(all).Build();
    }

    [Fact]
    public void Valid_production_settings_pass() => Assert.Empty(StartupChecks.Problems(Config()));

    [Theory]
    [InlineData("ConnectionStrings:Survey", "", "ConnectionStrings:Survey")]
    [InlineData("Survey:PublicBaseUrl", "https://survey.example.com", "example.com")]
    [InlineData("Survey:PublicBaseUrl", "http://surveys.example.org", "https://")]
    [InlineData("Survey:PublicBaseUrl", "https://localhost", "localhost")]
    [InlineData("Survey:PublicBaseUrl", "not a url", "https://")]
    [InlineData("Security:CookieSecure", "SameAsRequest", "SameAsRequest")]
    public void Bad_settings_are_named(string key, string value, string expected) =>
        Assert.Contains(StartupChecks.Problems(Config((key, value))), p => p.Contains(expected));

    [Theory]
    [InlineData("Brevo", "Email:Brevo:ApiKey")]
    [InlineData("Smtp", "Email:Smtp:Host")]
    public void Mail_provider_without_credentials_is_rejected(string provider, string expected) =>
        Assert.Contains(StartupChecks.Problems(Config(("Email:Provider", provider))), p => p.Contains(expected));

    [Fact]
    public void Brevo_with_key_passes() =>
        Assert.Empty(StartupChecks.Problems(Config(("Email:Provider", "Brevo"), ("Email:Brevo:ApiKey", "k"))));

    [Fact]
    public void Version_is_known() => Assert.False(string.IsNullOrWhiteSpace(AppVersion.Value));
}
