using Microsoft.AspNetCore.Builder;
using System.Net;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace SurveySystem.Tests.Infrastructure;

/// <summary>Boots the real app (Production-like "Testing" environment) against its own database.</summary>
public sealed class AppFactory(string connectionString, IDictionary<string, string?>? overrides = null) : WebApplicationFactory<Program>
{
    public const string AdminUser = "admin";
    public const string AdminPassword = "Correct-Horse-Battery-9";
    public string ConnectionString { get; } = connectionString;
    public Action<IServiceCollection>? ConfigureServices { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Survey"] = ConnectionString,
            ["Security:CookieSecure"] = "Always",
            ["RateLimiting:Enabled"] = "false",
            ["Outbox:Enabled"] = "false",
            ["Email:Provider"] = "Log",
            ["Bootstrap:AdminUserName"] = AdminUser,
            ["Bootstrap:AdminPassword"] = AdminPassword,
            ["Showcase:Enabled"] = "false",
            ["Logging:LogLevel:Default"] = "Warning",
            // Results are read right after answering in many tests; the cache has its own test.
            ["Caching:ResultsTtlSeconds"] = "0",
        };
        if (overrides is not null) foreach (var kv in overrides) settings[kv.Key] = kv.Value;
        foreach (var kv in settings) builder.UseSetting(kv.Key, kv.Value);
        // TestServer has no peer address; real Kestrel always has one. Simulate an untrusted public client
        // so forwarded-header trust is tested realistically.
        builder.ConfigureServices(s => s.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(new FakePeerFilter()));
        if (ConfigureServices is not null) builder.ConfigureServices(ConfigureServices);
    }

    public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = true,
    });

    public async Task<SqlConnection> DbAsync()
    {
        var c = new SqlConnection(ConnectionString);
        await c.OpenAsync();
        return c;
    }

    public async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var c = await DbAsync();
        return await c.ExecuteScalarAsync<T>(sql, args) ?? default!;
    }
}

public static partial class Html
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    [GeneratedRegex("name=\"Input.SubmissionToken\" value=\"([^\"]+)\"")]
    private static partial Regex SubmissionRegex();

    public static string Antiforgery(string html) => WebUtility.HtmlDecode(TokenRegex().Match(html).Groups[1].Value);
    public static string SubmissionToken(string html)
    {
        var m = SubmissionRegex().Match(html);
        if (m.Success) return m.Groups[1].Value;
        // attribute order can differ
        return Regex.Match(html, "id=\"Input_SubmissionToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    public static async Task<(string Html, string Token)> GetFormAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        return (html, Antiforgery(html));
    }

    public static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));
}

public sealed class FakePeerFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
{
    public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
    {
        app.Use(async (Microsoft.AspNetCore.Http.HttpContext ctx, Func<Task> n) => { ctx.Connection.RemoteIpAddress ??= System.Net.IPAddress.Parse("198.51.100.7"); await n(); });
        next(app);
    };
}
