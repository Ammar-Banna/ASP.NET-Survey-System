using System.Net;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using SurveySystem.Tests.Infrastructure;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>The owner has no host log access: errors must reach the database, the Health page and (rarely) their inbox.</summary>
public class ObservabilityTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    private readonly FlakySender _sender = new();
    protected override IDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Alerts:AdminEmail"] = "ops@example.com", ["Alerts:MaxPerDay"] = "2",
    };
    protected override Action<IServiceCollection> Services => s => s.Replace(ServiceDescriptor.Singleton<IEmailSender>(_sender));

    private ILogger Logger(string category) => App.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);

    /// <summary>The hosted worker may save the batch before the test's own flush does; wait for the rows either way.</summary>
    private async Task<int> SavedAsync(int expected)
    {
        await App.Services.GetRequiredService<ErrorLogWorker>().FlushAsync(default);
        for (var i = 0; i < 50; i++)
        {
            var n = await App.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ErrorLog");
            if (n >= expected) return n;
            await Task.Delay(100);
        }
        return await App.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ErrorLog");
    }

    [Fact]
    public async Task Logged_errors_are_saved_without_personal_data_and_alert_once_per_problem()
    {
        var log = Logger("Checkout");
        try { throw new InvalidOperationException("token for victim@example.com rejected"); }
        catch (Exception ex)
        {
            log.LogError(ex, "Payment failed for {Email}", "victim@example.com");
            log.LogError(ex, "Payment failed for {Email}", "other@example.com");   // same problem, other values
        }
        log.LogWarning("Warnings are not errors");

        Assert.Equal(2, await SavedAsync(2));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(DISTINCT Fingerprint) FROM dbo.ErrorLog"));
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ErrorLog WHERE Message LIKE '%@%' OR Exception LIKE '%@%'"));
        Assert.Contains("InvalidOperationException", await App.ScalarAsync<string>("SELECT TOP 1 Exception FROM dbo.ErrorLog"));
        Assert.Equal(1, await App.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.OutboxMessages WHERE MessageType = 'admin-alert'"));
    }

    [Fact]
    public async Task Errors_logged_while_the_database_is_away_are_saved_afterwards()
    {
        await App.ScalarAsync<int>("EXEC sp_rename 'dbo.ErrorLog', 'ErrorLogAway'; SELECT 0");
        Logger("Test.Outage").LogError("Database unreachable");
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => App.Services.GetRequiredService<ErrorLogWorker>().FlushAsync(default));
        await App.ScalarAsync<int>("EXEC sp_rename 'dbo.ErrorLogAway', 'ErrorLog'; SELECT 0");
        Assert.True(await SavedAsync(1) >= 1);
    }

    [Fact]
    public async Task Alerts_stop_at_the_daily_limit()
    {
        for (var i = 0; i < 4; i++) Logger($"Problem{i}").LogError("Problem number " + i);
        await SavedAsync(4);
        await App.Services.GetRequiredService<ErrorLogWorker>().FlushAsync(default);
        Assert.Equal(2, await App.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.OutboxMessages WHERE MessageType = 'admin-alert'"));
    }

    [Fact]
    public async Task Alert_is_mailed_to_the_admin_ahead_of_survey_confirmations()
    {
        await SubmitAsync(App.Browser(), email: "respondent@example.com");
        Logger("Db").LogError("Database timeout");
        await SavedAsync(1);
        await App.Services.GetRequiredService<OutboxWorker>().RunOnceAsync(default);

        var alert = Assert.Single(_sender.Sent, m => m.To == "ops@example.com");
        Assert.Contains("Error: Db", alert.Subject);
        Assert.Contains("Database timeout", alert.TextBody);
        Assert.Contains("/Admin/Health", alert.TextBody);
    }

    [Fact]
    public async Task Raising_an_alert_does_not_wait_for_answers_being_saved()
    {
        // An answer mid-transaction holds a lock on its confirmation mail row. The alert's daily count must skip it,
        // not wait for it: during an error storm that wait would stall every answer behind it.
        await using var c = await App.DbAsync();
        await using var tx = c.BeginTransaction();
        await c.ExecuteAsync("INSERT INTO dbo.OutboxMessages (MessageType, Payload, DedupKey) VALUES ('survey-confirmation', '{}', 'in-flight-1')", transaction: tx);

        var raise = App.Services.GetRequiredService<AdminAlerts>().RaiseAsync("probe", "Probe", "body");
        var finished = await Task.WhenAny(raise, Task.Delay(TimeSpan.FromSeconds(5))) == raise;
        tx.Rollback();

        Assert.True(finished, "the alert waited for an unrelated in-flight answer");
        Assert.True(await raise);
    }

    [Fact]
    public async Task Health_page_shows_counters_and_grouped_errors_to_admins_only()
    {
        Assert.Equal(HttpStatusCode.Redirect, (await App.Browser().GetAsync("/Admin/Health")).StatusCode);

        Logger("Results").LogError("Chart query failed");
        await SavedAsync(1);
        var admin = await LoggedInAdminAsync();
        var html = await admin.GetStringAsync("/Admin/Health");
        Assert.Contains("System health", html);
        Assert.Contains("Chart query failed", html);
        Assert.Contains("o***@example.com", html);     // the alert address is masked
        Assert.DoesNotContain("ops@example.com", html);
    }

    [Fact]
    public async Task Errors_older_than_14_days_are_purged()
    {
        Logger("Old").LogError("Ancient problem");
        await SavedAsync(1);
        await App.ScalarAsync<int>("UPDATE dbo.ErrorLog SET OccurredAt = DATEADD(DAY, -15, SYSUTCDATETIME()); SELECT 0");
        await App.Services.GetRequiredService<RetentionWorker>().RunOnceAsync(default);
        Assert.Equal(0, await App.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.ErrorLog"));
    }
}
