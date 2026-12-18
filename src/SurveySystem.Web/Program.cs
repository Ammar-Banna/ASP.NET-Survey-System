using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var isCli = args.Length > 0 && args[0] is "migrate" or "admin";

// ---------- Logging: structured JSON with trace correlation (no PII; see Pii helper) ----------
builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment()) builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.IncludeScopes = true; });
else builder.Logging.AddJsonConsole(o => { o.IncludeScopes = true; o.UseUtcTimestamp = true; o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ"; });
builder.Logging.Configure(o => o.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);

// ---------- Options ----------
builder.Services.Configure<SurveyOptions>(config.GetSection("Survey"));
builder.Services.Configure<CachingOptions>(config.GetSection("Caching"));
builder.Services.Configure<RateLimitingOptions>(config.GetSection("RateLimiting"));
builder.Services.Configure<SecurityOptions>(config.GetSection("Security"));
builder.Services.Configure<EmailOptions>(config.GetSection("Email"));
builder.Services.Configure<OutboxOptions>(config.GetSection("Outbox"));
var security = config.GetSection("Security").Get<SecurityOptions>() ?? new SecurityOptions();
var rateLimits = config.GetSection("RateLimiting").Get<RateLimitingOptions>() ?? new RateLimitingOptions();
var cookieSecure = security.CookieSecure == "SameAsRequest" ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
var cookiePrefix = cookieSecure == CookieSecurePolicy.Always ? "__Host-" : "";

// ---------- Core services (all stateless / per-request; nothing pins a user to one instance) ----------
builder.Services.AddSingleton<Db>();
builder.Services.AddSingleton<MigrationRunner>();
builder.Services.AddSingleton<AppMetrics>();
builder.Services.AddSingleton<Loc>();
builder.Services.AddMemoryCache(o => o.SizeLimit = 1_000);
builder.Services.AddSingleton<LookupService>();
builder.Services.AddScoped<SurveyService>();
builder.Services.AddScoped<AdminUserService>();
builder.Services.AddSingleton<ResponsesRepository>();
builder.Services.AddScoped<AuditLog>();
builder.Services.AddScoped<OutboxAdmin>();
builder.Services.AddSingleton<IEmailSender>(sp => config["Email:Provider"] switch
{
    "Smtp" => ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp),
    "File" => ActivatorUtilities.CreateInstance<FileEmailSender>(sp),
    _ => ActivatorUtilities.CreateInstance<LogEmailSender>(sp),
});
builder.Services.AddSingleton<OutboxWorker>();
builder.Services.AddSingleton<RetentionWorker>();
if (!isCli)
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<OutboxWorker>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<RetentionWorker>());
}

// Shared key ring → cookies/antiforgery tokens are valid on every instance behind the load balancer.
var connectionString = config.GetConnectionString("Survey") ?? throw new InvalidOperationException("ConnectionStrings:Survey missing");
builder.Services.AddDataProtection()
    .SetApplicationName("SurveySystem")
    .AddKeyManagementOptions(o => o.XmlRepository = new SqlXmlRepository(connectionString));

// ---------- Auth: cookie, sliding 30 min, invalidated server-side when the security stamp changes ----------
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = cookiePrefix + "auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = cookieSecure;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        o.SlidingExpiration = true;
        o.LoginPath = "/Admin/Login";
        o.AccessDeniedPath = "/Admin/Login";
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var id = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var stamp = ctx.Principal?.FindFirstValue("stamp");
            var users = ctx.HttpContext.RequestServices.GetRequiredService<AdminUserService>();
            var user = int.TryParse(id, out var uid) ? await users.FindAsync(uid) : null;
            if (user is null || user.SecurityStamp.ToString() != stamp)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(o =>
{
    o.Cookie.Name = cookiePrefix + "af";
    o.Cookie.SecurePolicy = cookieSecure;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.HeaderName = "X-CSRF-TOKEN";
});

// Emit Arabic (and all other scripts) as real characters, not &#x...; entities (~40% smaller Arabic pages).
// HTML-significant characters (<, >, &, quotes) are still always encoded.
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(o =>
    o.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/Admin");
    o.Conventions.AllowAnonymousToPage("/Admin/Login");
    o.Conventions.AllowAnonymousToPage("/Admin/TwoFactor");
});

// ---------- Localization: English default, Arabic via cookie toggle ----------
builder.Services.Configure<RequestLocalizationOptions>(o =>
{
    var cultures = Loc.SupportedCultures.Select(c => new CultureInfo(c)).ToList();
    o.DefaultRequestCulture = new RequestCulture("en");
    o.SupportedCultures = cultures;
    o.SupportedUICultures = cultures;
    o.RequestCultureProviders = [new CookieRequestCultureProvider()];
});

// ---------- Reverse proxy: trust X-Forwarded-* ONLY from configured proxies (anti IP-spoofing) ----------
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    foreach (var p in security.KnownProxies) o.KnownProxies.Add(IPAddress.Parse(p));
    foreach (var n in security.KnownNetworks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(n));
});

// ---------- Rate limiting: per client IP; strict on login and submit ----------
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = (ctx, _) =>
    {
        if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            ctx.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        ctx.HttpContext.RequestServices.GetRequiredService<AppMetrics>().RateLimited(SensitivePolicy(ctx.HttpContext.Request) ?? "general");
        return ValueTask.CompletedTask;
    };
    if (!rateLimits.Enabled) return;
    var general = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        ctx.Request.Path.StartsWithSegments("/health") || IsStaticAsset(ctx.Request)
            ? RateLimitPartition.GetNoLimiter("exempt")
            : RateLimitPartition.GetFixedWindowLimiter("g:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.GeneralPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    var sensitive = PartitionedRateLimiter.Create<HttpContext, string>(ctx => SensitivePolicy(ctx.Request) switch
    {
        "submit" => RateLimitPartition.GetFixedWindowLimiter("s:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.SubmitPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }),
        "login" => RateLimitPartition.GetFixedWindowLimiter("l:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.LoginPer15Minutes, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 }),
        _ => RateLimitPartition.GetNoLimiter("none"),
    });
    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(general, sensitive);
});

// ---------- Health & telemetry ----------
builder.Services.AddHealthChecks().AddAsyncCheck("sql", async ct =>
{
    try
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(connectionString);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        await connection.OpenAsync(cts.Token);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(cts.Token);
        return HealthCheckResult.Healthy();
    }
    catch (Exception ex)
    {
        return HealthCheckResult.Unhealthy("database unreachable", ex);
    }
}, tags: ["ready"]);

var otlp = !string.IsNullOrEmpty(config["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("survey-system", serviceInstanceId: Environment.MachineName))
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health") && !ctx.Request.Path.StartsWithSegments("/metrics"));
        t.AddHttpClientInstrumentation();
        t.AddSqlClientInstrumentation();
        if (otlp) t.AddOtlpExporter();
    })
    .WithMetrics(m =>
    {
        m.AddAspNetCoreInstrumentation();
        m.AddMeter(AppMetrics.MeterName, "System.Net.Http", "Microsoft.AspNetCore.RateLimiting");
        m.AddPrometheusExporter();
        if (otlp) m.AddOtlpExporter();
    });

builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 64 * 1024;          // forms are tiny; reject large bodies early
    k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
    k.Limits.Http2.MaxStreamsPerConnection = 100;     // bounds HTTP/2 rapid-reset style abuse (Kestrel is patched for CVE-2023-44487)
    k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
});

var app = builder.Build();

// ---------- CLI: migrate / admin create|unlock|reset-2fa ----------
if (isCli) return await Cli.RunAsync(app, args);

if (config.GetValue("Database:MigrateOnStartup", true))
    await app.Services.GetRequiredService<MigrationRunner>().MigrateAsync();
await SharedKeyRing.EnsureAsync(app.Services, connectionString);
await Cli.BootstrapAdminAsync(app);

// ---------- Pipeline ----------
app.UseForwardedHeaders();
if (app.Environment.IsDevelopment()) app.UseDeveloperExceptionPage();
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/Status/{0}");
app.UseSecurityHeaders();
app.UseRequestLogging();
app.UseMetricsGuard(app.Environment);
app.UseRequestLocalization();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
app.MapPrometheusScrapingEndpoint("/metrics");
app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();

app.MapPost("/culture", ([FromForm] string culture, [FromForm] string? returnUrl, HttpContext ctx) =>
{
    if (!Loc.SupportedCultures.Contains(culture)) culture = "en";
    ctx.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
        CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
        new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true, SameSite = SameSiteMode.Lax, Secure = ctx.Request.IsHttps, HttpOnly = true });
    // Only local return URLs: no open redirect.
    var target = !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\") ? returnUrl : "/";
    return Results.LocalRedirect(target);
});

app.MapPost("/Admin/Logout", async (HttpContext ctx, AuditLog audit) =>
{
    await audit.WriteAsync(ctx.User.Identity?.Name, "logout");
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.LocalRedirect("/Admin/Login");
}).RequireAuthorization();

app.MapGet("/Admin/Export", async (HttpContext ctx, ResponsesRepository repo, AuditLog audit) =>
{
    await audit.WriteAsync(ctx.User.Identity?.Name, "export");
    ctx.Response.ContentType = "text/csv; charset=utf-8";
    ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"survey-responses-{DateTime.UtcNow:yyyy-MM-dd}.csv\"";
    ctx.Response.Headers.CacheControl = "no-store";
    await using var writer = new StreamWriter(ctx.Response.Body, Csv.Encoding);
    await writer.WriteAsync(Csv.Line("ID", "Full name", "Email", "Gender", "Age", "Country", "Skills", "Submitted (UTC)"));
    await foreach (var r in repo.StreamAllAsync(Loc.CurrentCulture, ctx.RequestAborted))
        await writer.WriteAsync(Csv.Line(r.ResponseID.ToString(CultureInfo.InvariantCulture), r.FullName, r.Email, r.Gender, r.Age, r.Country, r.Skills,
            r.SubmissionDate.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
}).RequireAuthorization();

await app.RunAsync();
return 0;

static string ClientKey(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

static bool IsStaticAsset(HttpRequest r) =>
    r.Path.StartsWithSegments("/css") || r.Path.StartsWithSegments("/js") || r.Path.StartsWithSegments("/fonts") ||
    r.Path.StartsWithSegments("/img") || r.Path.Equals("/favicon.ico");

static string? SensitivePolicy(HttpRequest r)
{
    if (!HttpMethods.IsPost(r.Method)) return null;
    var p = r.Path.Value?.TrimEnd('/') ?? "";
    if (p is "" or "/Index") return "submit";
    if (p.StartsWith("/Admin/Login", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/Admin/TwoFactor", StringComparison.OrdinalIgnoreCase)) return "login";
    return null;
}

public partial class Program;
