using System.Net;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Integration;

public sealed class FlakySender : IEmailSender
{
    public int FailuresLeft;
    public readonly List<OutgoingEmail> Sent = [];
    public Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        if (Interlocked.Decrement(ref FailuresLeft) >= 0) throw new IOException("SMTP 421 try again later for someone@example.com");
        lock (Sent) Sent.Add(email);
        return Task.CompletedTask;
    }
}

public class OutboxTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    private readonly FlakySender _sender = new();
    protected override IDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Outbox:BaseBackoffSeconds"] = "0", ["Outbox:MaxAttempts"] = "3", ["Email:DailyCap"] = "3",
    };
    protected override Action<IServiceCollection> Services => s => s.Replace(ServiceDescriptor.Singleton<IEmailSender>(_sender));

    private Task<int> RunWorker() => App.Services.GetRequiredService<OutboxWorker>().RunOnceAsync(default);

    [Fact]
    public async Task Transient_failure_is_retried_then_delivered_once_with_pii_scrubbed_errors()
    {
        _sender.FailuresLeft = 1;
        await SubmitAsync(App.Browser(), email: "retry@example.com");
        await RunWorker();                                            // fails → retry scheduled
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT Status FROM OutboxMessages"));
        Assert.DoesNotContain("@", await App.ScalarAsync<string>("SELECT LastError FROM OutboxMessages"));
        await RunWorker();                                            // succeeds
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT Status FROM OutboxMessages"));
        await RunWorker();                                            // nothing left: no duplicate send
        Assert.Single(_sender.Sent);
        Assert.Equal("retry@example.com", _sender.Sent[0].To);
        Assert.StartsWith("survey-confirmation-", _sender.Sent[0].MessageId);
    }

    [Fact]
    public async Task Permanent_failure_ends_in_dead_letter_visible_to_admin_and_can_be_redriven()
    {
        _sender.FailuresLeft = 100;
        await SubmitAsync(App.Browser(), email: "dead@example.com");
        for (var i = 0; i < 3; i++) await RunWorker();
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT Status FROM OutboxMessages"));   // dead after MaxAttempts
        await SubmitAsync(App.Browser(), email: "next@example.com");
        Assert.Equal(0, await RunWorker());   // circuit is open: the worker stops calling the failing provider
        var admin = await LoggedInAdminAsync();
        Assert.Contains("badge-danger", await admin.GetStringAsync("/Admin/Outbox"));

        _sender.FailuresLeft = 0;
        var af = Html.Antiforgery(await admin.GetStringAsync("/Admin/Outbox"));
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostAsync("/Admin/Outbox?handler=Retry", Html.Form(("__RequestVerificationToken", af)))).StatusCode);
        // a fresh worker = state after the 60 s break duration has elapsed
        await ActivatorUtilities.CreateInstance<OutboxWorker>(App.Services).RunOnceAsync(default);
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages WHERE Status = 1"));
    }

    [Fact]
    public async Task Daily_cap_bounds_cost_even_under_a_flood()
    {
        for (var i = 0; i < 6; i++) await SubmitAsync(App.Browser(), email: $"flood{i}@example.com");
        await RunWorker(); await RunWorker();
        Assert.Equal(3, _sender.Sent.Count);
        Assert.Equal(3, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages WHERE Status = 0"));
    }

    [Fact]
    public async Task Account_mail_jumps_the_queue_of_survey_confirmations()
    {
        // A burst of answers must not hold back a new member's verification link until tomorrow's quota.
        for (var i = 0; i < 4; i++) await SubmitAsync(App.Browser(), email: $"queued{i}@example.com");
        var visitor = App.Browser();
        var (_, af) = await Html.GetFormAsync(visitor, "/Account/Register");
        await visitor.PostAsync("/Account/Register", Html.Form(("__RequestVerificationToken", af), ("DisplayName", "New Member"),
            ("Email", "member@example.com"), ("Password", "Purple-Monkey-Dish-42"), ("ConfirmPassword", "Purple-Monkey-Dish-42"), ("AcceptTerms", "true")));

        await RunWorker();   // cap 3/day in this class: only three of five go out today
        Assert.Contains(_sender.Sent, m => m.To == "member@example.com");
    }

    private OutboxWorker WorkerWith(int dailyCap, int leaseSeconds) => ActivatorUtilities.CreateInstance<OutboxWorker>(App.Services,
        Options.Create(new EmailOptions { DailyCap = dailyCap }), Options.Create(new OutboxOptions { LeaseSeconds = leaseSeconds, BatchSize = 10 }));

    [Fact]
    public async Task Messages_that_cannot_start_within_the_lease_go_back_unsent()
    {
        for (var i = 0; i < 4; i++) await SubmitAsync(App.Browser(), email: $"slow{i}@example.com");
        await WorkerWith(dailyCap: 100, leaseSeconds: 1).RunOnceAsync(default); // shorter than one send may take
        Assert.Single(_sender.Sent);
        Assert.Equal(3, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages WHERE Status = 0 AND Attempts = 0 AND LockedUntil IS NULL"));
    }

    [Fact]
    public async Task Two_workers_never_send_the_same_message_twice()
    {
        for (var i = 0; i < 20; i++) await SubmitAsync(App.Browser(), email: $"w{i}@example.com");
        var w1 = WorkerWith(dailyCap: 100, leaseSeconds: 120);
        var w2 = WorkerWith(dailyCap: 100, leaseSeconds: 120);
        await Task.WhenAll(w1.RunOnceAsync(default), w2.RunOnceAsync(default));
        var ids = _sender.Sent.Select(s => s.MessageId).ToList();
        Assert.Equal(20, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }
}

public class RetentionAndMigrationTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    private static readonly int MigrationCount = typeof(MigrationRunner).Assembly.GetManifestResourceNames()
        .Count(n => n.Contains(".Data.Migrations.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal));

    [Fact]
    public async Task Expired_responses_and_old_outbox_rows_are_purged()
    {
        await SubmitAsync(App.Browser(), email: "old@example.com");
        await SubmitAsync(App.Browser(), email: "new@example.com");
        await using (var c = await App.DbAsync())
        {
            await c.ExecuteAsync("UPDATE SurveyResponses SET SubmissionDate = DATEADD(DAY, -800, SYSUTCDATETIME()) WHERE Email = 'old@example.com'");
            await c.ExecuteAsync("UPDATE OutboxMessages SET Status = 1, ProcessedAt = DATEADD(DAY, -20, SYSUTCDATETIME())");
        }
        var deleted = await App.Services.GetRequiredService<RetentionWorker>().RunOnceAsync(default);
        Assert.Equal(1, deleted);
        Assert.Equal("new@example.com", await App.ScalarAsync<string>("SELECT Email FROM SurveyResponses"));
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM OutboxMessages"));
    }

    [Fact]
    public async Task Migrations_are_idempotent_and_safe_when_instances_start_together()
    {
        var runner = App.Services.GetRequiredService<MigrationRunner>();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => runner.MigrateAsync()));
        Assert.Equal(MigrationCount, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SchemaVersions"));
    }

    [Fact]
    public async Task Fresh_server_without_the_database_is_provisioned_on_first_start()
    {
        var name = "SurveyFresh_" + Guid.NewGuid().ToString("N")[..12];
        var cs = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(Sql.ServerConnectionString) { InitialCatalog = name, TrustServerCertificate = true }.ConnectionString;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Survey"] = cs }).Build();
        var runner = new MigrationRunner(new Db(config), config, Microsoft.Extensions.Logging.Abstractions.NullLogger<MigrationRunner>.Instance);
        try
        {
            // Two instances booting at the same moment against an empty server.
            await Task.WhenAll(runner.MigrateAsync(), runner.MigrateAsync());
            await using var c = new Microsoft.Data.SqlClient.SqlConnection(cs);
            Assert.Equal(MigrationCount, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM SchemaVersions"));
            Assert.Equal(6, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM Ages"));
        }
        finally { await Sql.DropDatabaseAsync(cs); }
    }
}

public class RateLimitTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    protected override IDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["RateLimiting:Enabled"] = "true", ["RateLimiting:SubmitPerHour"] = "3", ["RateLimiting:LoginPer15Minutes"] = "3",
    };

    [Fact]
    public async Task Submissions_beyond_the_limit_get_429_with_retry_after_and_spoofed_ips_do_not_help()
    {
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            var client = App.Browser();
            // Attacker rotates X-Forwarded-For: must be ignored because the peer is not a trusted proxy.
            client.DefaultRequestHeaders.Add("X-Forwarded-For", $"203.0.113.{i}");
            var res = await SubmitAsync(client, email: $"rl{i}@example.com");
            statuses.Add(res.StatusCode);
            if (res.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.True(res.Headers.RetryAfter is not null || res.Headers.Contains("Retry-After"));
                Assert.Contains("Too many attempts", await res.Content.ReadAsStringAsync());
            }
        }
        Assert.Equal(3, statuses.Count(s => s == HttpStatusCode.Redirect));
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        Assert.Equal(3, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses"));
    }

    [Fact]
    public async Task Login_endpoint_is_throttled()
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Admin/Login");
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
            codes.Add((await client.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", "admin"), ("Password", "nope-nope-" + i)))).StatusCode);
        Assert.Equal(2, codes.Count(c => c == HttpStatusCode.TooManyRequests));
    }
}

public class MetricsTokenTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    protected override IDictionary<string, string?> Overrides => new Dictionary<string, string?> { ["Security:MetricsToken"] = "s3cret-token" };

    [Fact]
    public async Task Metrics_require_the_bearer_token()
    {
        var client = App.Browser();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/metrics")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "s3cret-token");
        await client.GetAsync("/skills");
        var body = await client.GetStringAsync("/metrics");
        Assert.Contains("http_server_request_duration", body);
        Assert.DoesNotContain("@example.com", body);
    }
}

public class DatabaseOutageTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    [Fact]
    public async Task Submit_during_db_outage_returns_503_with_answers_kept_then_recovers_without_restart()
    {
        var client = App.Browser();
        var (html, af) = await Html.GetFormAsync(client, "/skills");          // warms the lookup cache
        var token = Html.SubmissionToken(html);
        var name = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(App.ConnectionString).InitialCatalog;
        async Task SetDb(string state)
        {
            await using var c = new Microsoft.Data.SqlClient.SqlConnection(Sql.ServerConnectionString);
            await c.ExecuteAsync($"ALTER DATABASE [{name}] SET {state} WITH ROLLBACK IMMEDIATE");
        }
        var form = new[]
        {
            ("__RequestVerificationToken", af), ("Input.SubmissionToken", token), ("Input.Email", "outage@example.com"),
            ("Input.FullName", "Outage Person"), ("Input.AgeId", "3"), ("Input.GenderId", "1"), ("Input.CountryId", "1"), ("Input.Consent", "true"),
        };

        await SetDb("OFFLINE");
        try
        {
            var down = await client.PostAsync("/skills", Html.Form(form));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
            Assert.True(down.Headers.Contains("Retry-After"));
            var body = await down.Content.ReadAsStringAsync();
            Assert.Contains("couldn", body);                               // the friendly "couldn't save" notice
            Assert.Contains("value=\"outage@example.com\"", body);        // answers kept
            Assert.Contains(token, body);                                  // same idempotency key → safe retry
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/About")).StatusCode); // rest of the site still up
        }
        finally { await SetDb("ONLINE"); }

        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        var up = await client.PostAsync("/skills", Html.Form(form));
        Assert.Equal(HttpStatusCode.Redirect, up.StatusCode);
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM SurveyResponses WHERE Email = 'outage@example.com'"));
    }
}

public class MultiInstanceTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    [Fact]
    public async Task Two_instances_booting_together_on_a_fresh_database_share_one_key_ring()
    {
        // Found in CI: on an empty DataProtectionKeys table both instances created their own key, so a form
        // rendered by instance A failed antiforgery validation on instance B (400) behind the load balancer.
        var cs = await Sql.CreateDatabaseAsync();
        using var a = new AppFactory(cs);
        using var b = new AppFactory(cs);
        try
        {
            await Task.WhenAll(Task.Run(() => a.Server), Task.Run(() => b.Server));

            var ca = a.Browser();
            var form = await ca.GetAsync("/skills");
            var html = await form.Content.ReadAsStringAsync();
            var cookies = string.Join("; ", form.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

            var cb = b.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
                { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost"), HandleCookies = false });
            using var post = new HttpRequestMessage(HttpMethod.Post, "/skills")
            {
                Content = Html.Form(SurveyFields(Html.SubmissionToken(html), Html.Antiforgery(html), email: "cross@example.com")),
            };
            post.Headers.Add("Cookie", cookies);
            var res = await cb.SendAsync(post);

            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal(1, await a.ScalarAsync<int>("SELECT COUNT(*) FROM DataProtectionKeys"));
        }
        finally
        {
            await a.DisposeAsync(); await b.DisposeAsync();
            await Sql.DropDatabaseAsync(cs);
        }
    }
}
