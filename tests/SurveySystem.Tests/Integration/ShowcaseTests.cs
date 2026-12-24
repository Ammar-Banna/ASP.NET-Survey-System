using System.Net;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Tests.Integration;

/// <summary>The public demo: created on start, published with public results, reachable at /demo, kept in step with its template.</summary>
public class ShowcaseTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    protected override IDictionary<string, string?>? Overrides => new Dictionary<string, string?> { ["Showcase:Enabled"] = "true" };

    [Fact]
    public async Task Demo_link_opens_the_published_tour_with_public_results()
    {
        var client = App.Browser();
        var res = await client.GetAsync("/demo");
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        var location = res.Headers.Location!.OriginalString;
        Assert.Matches("^/s/[a-z2-9]{10}$", location);

        var page = await client.GetStringAsync(location);
        Assert.Contains("A tour of Survey System", page);
        Assert.Contains("data-pipe=\"name\"", page);   // piping
        Assert.Contains("data-goto=\"s2\"", page);     // branching

        await using var db = await App.DbAsync();
        var row = await db.QuerySingleAsync<(byte Status, bool PublicResults, int? Version)>(
            "SELECT Status, PublicResults, PublishedVersion FROM Surveys WHERE PublicId = @id", new { id = location[3..] });
        Assert.Equal(1, row.Status);
        Assert.True(row.PublicResults);
        Assert.Equal(1, row.Version);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(location + "/live")).StatusCode);
    }

    [Theory]
    [InlineData("/", "Surveys people enjoy answering", "share-home.jpg")]
    [InlineData("/demo", "A tour of Survey System", "share-survey.jpg")]
    public async Task Shared_links_carry_a_title_and_a_picture(string path, string title, string picture)
    {
        var client = App.Browser();
        var res = await client.GetAsync(path);
        if (res.StatusCode == HttpStatusCode.Redirect) res = await client.GetAsync(res.Headers.Location);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains($"property=\"og:title\" content=\"{title}\"", html);
        var url = System.Text.RegularExpressions.Regex.Match(html, "og:image\" content=\"([^\"]+)\"").Groups[1].Value;
        Assert.True(Uri.TryCreate(url, UriKind.Absolute, out var uri), url); // previews ignore relative addresses
        Assert.Contains(picture + "?v=", url);

        var image = await client.GetAsync(uri!.PathAndQuery);
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType!.MediaType);
        Assert.InRange((await image.Content.ReadAsByteArrayAsync()).Length, 10_000, 300_000); // bigger ones are skipped by messaging apps
    }

    [Fact]
    public async Task Starting_again_changes_nothing_while_the_template_is_unchanged()
    {
        using (var scope = App.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<Showcase>().EnsureAsync();
        using (var scope = App.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<Showcase>().EnsureAsync();

        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE Email = @e", new { e = Showcase.Email }));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys s JOIN Accounts a ON a.AccountID = s.OwnerID WHERE a.Email = @e", new { e = Showcase.Email }));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyVersions v JOIN Surveys s ON s.SurveyID = v.SurveyID JOIN Accounts a ON a.AccountID = s.OwnerID WHERE a.Email = @e", new { e = Showcase.Email }));
    }

    [Fact]
    public async Task A_demo_edited_away_from_the_template_is_republished_on_start()
    {
        await using (var db = await App.DbAsync()) await db.ExecuteAsync("""
            UPDATE v SET DefinitionJson = REPLACE(DefinitionJson, 'A tour of Survey System', 'Stale title')
              FROM SurveyVersions v JOIN Surveys s ON s.SurveyID = v.SurveyID JOIN Accounts a ON a.AccountID = s.OwnerID WHERE a.Email = @e
            """, new { e = Showcase.Email });
        ((MemoryCache)App.Services.GetRequiredService<IMemoryCache>()).Clear(); // published versions are cached as immutable

        using (var scope = App.Services.CreateScope()) await scope.ServiceProvider.GetRequiredService<Showcase>().EnsureAsync();

        Assert.Equal(2, await App.ScalarAsync<int>("SELECT PublishedVersion FROM Surveys s JOIN Accounts a ON a.AccountID = s.OwnerID WHERE a.Email = @e", new { e = Showcase.Email }));
    }

    [Fact]
    public async Task Nobody_can_sign_in_as_the_demo_owner()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Account/Login");
        var res = await client.PostAsync("/Account/Login", Html.Form(("__RequestVerificationToken", af), ("Email", Showcase.Email), ("Password", "")));
        Assert.NotEqual(HttpStatusCode.Redirect, res.StatusCode);
    }
}

/// <summary>Seeding off at start, so the race below starts from an empty database.</summary>
public class ShowcaseRaceTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    [Fact]
    public async Task Instances_starting_together_create_one_demo()
    {
        await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<Showcase>().EnsureAsync();
        }));

        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Accounts WHERE Email = @e", new { e = Showcase.Email }));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM Surveys s JOIN Accounts a ON a.AccountID = s.OwnerID WHERE a.Email = @e", new { e = Showcase.Email }));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyVersions v JOIN Surveys s ON s.SurveyID = v.SurveyID JOIN Accounts a ON a.AccountID = s.OwnerID WHERE a.Email = @e", new { e = Showcase.Email }));
    }
}
