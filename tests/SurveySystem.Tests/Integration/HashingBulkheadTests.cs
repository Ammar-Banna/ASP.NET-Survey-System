using System.Net;
using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>A sign-in flood may only use a bounded number of workers for password hashing.</summary>
public class HashingBulkheadTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    // Per-IP limits stay off (as in every test); the bulkhead must work regardless.
    protected override IDictionary<string, string?>? Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:HashingConcurrency"] = "1",
        ["RateLimiting:HashingQueue"] = "0",
    };

    [Fact]
    public async Task Parallel_sign_ins_beyond_the_bulkhead_are_told_to_retry()
    {
        var clients = Enumerable.Range(0, 12).Select(_ => App.Browser()).ToArray();
        var forms = await Task.WhenAll(clients.Select(async c => (c, (await Html.GetFormAsync(c, "/Account/Login")).Token)));
        var results = await Task.WhenAll(forms.Select(f => f.c.PostAsync("/Account/Login",
            Html.Form(("__RequestVerificationToken", f.Token), ("Email", "nobody@example.com"), ("Password", "Wrong-Password-123")))));

        var rejected = results.Where(r => r.StatusCode == HttpStatusCode.TooManyRequests).ToList();
        Assert.NotEmpty(rejected);
        Assert.All(rejected, r => Assert.Equal("2", r.Headers.GetValues("Retry-After").Single()));
        Assert.Contains(results, r => r.StatusCode != HttpStatusCode.TooManyRequests); // the ones admitted are served

        // Answering surveys is never behind the bulkhead.
        Assert.Equal(HttpStatusCode.OK, (await App.Browser().GetAsync("/")).StatusCode);
    }
}
