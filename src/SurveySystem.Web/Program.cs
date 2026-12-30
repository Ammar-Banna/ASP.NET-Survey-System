using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Startup;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var isCli = args.Length > 0 && args[0] is "migrate" or "admin";
StartupChecks.ThrowIfInvalid(config, builder.Environment);

var security = config.GetSection("Security").Get<SecurityOptions>() ?? new SecurityOptions();
var rateLimits = config.GetSection("RateLimiting").Get<RateLimitingOptions>() ?? new RateLimitingOptions();
var cookies = CookieRules.From(security);
var connectionString = config.GetConnectionString("Survey") ?? throw new InvalidOperationException("ConnectionStrings:Survey missing");

// Each step is an extension method in Startup/.
builder.AddLogs();
builder.Services.AddSettings(config);
builder.Services.AddFeatures();
if (!isCli) builder.Services.AddBackgroundWorkers();
builder.Services.AddSharedKeys(connectionString);
builder.Services.AddSignIn(cookies);
builder.Services.AddPages();
builder.Services.AddLanguages();
builder.Services.AddProxyAndHttps(security);
builder.Services.AddRateLimits(rateLimits);
builder.AddHealthAndTelemetry(connectionString);
builder.WebHost.LimitRequests();

var app = builder.Build();

// migrate / admin create|unlock|reset-2fa
if (isCli) return await Cli.RunAsync(app, args);

if (config.GetValue("Database:MigrateOnStartup", true))
    await app.Services.GetRequiredService<MigrationRunner>().MigrateAsync();
await SharedKeyRing.EnsureAsync(app.Services, connectionString);
await Cli.BootstrapAdminAsync(app);
await Showcase.EnsureOnStartupAsync(app);

app.Logger.LogInformation("Survey System {AppVersion} starting in {Environment}", AppVersion.Value, app.Environment.EnvironmentName);

app.UsePipeline(cookies);
app.MapCoreEndpoints();
app.MapFormsEndpoints();
app.MapSiteFiles();

await app.RunAsync();
return 0;

public partial class Program;
