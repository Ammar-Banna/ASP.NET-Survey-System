using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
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
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
var isCli = args.Length > 0 && args[0] is "migrate" or "admin";
StartupChecks.ThrowIfInvalid(config, builder.Environment);

// ---------- Logging: structured JSON with trace correlation (no PII; see Pii helper) ----------
builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment()) builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.IncludeScopes = true; });
else builder.Logging.AddJsonConsole(o => { o.IncludeScopes = true; o.UseUtcTimestamp = true; o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ"; });
builder.Logging.Configure(o => o.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);
// Errors also go to the app's own database: the free host gives no log access (D-14).
builder.Services.AddSingleton<ErrorLogSink>();
builder.Logging.Services.AddSingleton<ILoggerProvider, DbErrorLoggerProvider>();

// ---------- Options ----------
builder.Services.Configure<SurveyOptions>(config.GetSection("Survey"));
builder.Services.Configure<CachingOptions>(config.GetSection("Caching"));
builder.Services.Configure<RateLimitingOptions>(config.GetSection("RateLimiting"));
builder.Services.Configure<SecurityOptions>(config.GetSection("Security"));
builder.Services.Configure<EmailOptions>(config.GetSection("Email"));
builder.Services.Configure<OutboxOptions>(config.GetSection("Outbox"));
builder.Services.Configure<PlatformOptions>(config.GetSection("Platform"));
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
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<SurveyStore>();
builder.Services.AddScoped<ResponseService>();
builder.Services.AddScoped<QuestionHistory>();
builder.Services.AddScoped<ResultsService>();
builder.Services.AddScoped<ResponseReader>();
builder.Services.AddScoped<PlatformAdmin>();
builder.Services.AddScoped<OpsReport>();
builder.Services.AddSingleton<Templates>();
builder.Services.AddScoped<Showcase>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<StorageGuard>();
builder.Services.AddSingleton<IEmailSender>(sp => config["Email:Provider"] switch
{
    "Smtp" => ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp),
    "Brevo" => ActivatorUtilities.CreateInstance<BrevoEmailSender>(sp,
        sp.GetRequiredService<IHttpClientFactory>().CreateClient("brevo")),
    "File" => ActivatorUtilities.CreateInstance<FileEmailSender>(sp),
    _ => ActivatorUtilities.CreateInstance<LogEmailSender>(sp),
});
builder.Services.AddHttpClient("brevo", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.Configure<CaptchaOptions>(config.GetSection("Captcha"));
builder.Services.AddHttpClient("turnstile", c => c.Timeout = TimeSpan.FromSeconds(5));
builder.Services.AddSingleton<TurnstileVerifier>();
builder.Services.AddSingleton<OutboxWorker>();
builder.Services.AddSingleton<RetentionWorker>();
builder.Services.Configure<AlertOptions>(config.GetSection("Alerts"));
builder.Services.AddSingleton<AdminAlerts>();
builder.Services.AddSingleton<ErrorLogWorker>();
if (!isCli)
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ErrorLogWorker>());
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
        // Lax, so a link from an e-mail or chat opens signed in. Cross-site POSTs still carry no cookie, and every form has a token.
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = cookieSecure;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
        o.SlidingExpiration = true;
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/Login";
        // Each area sends people to its own sign-in page (platform admins vs members).
        static string LoginFor(HttpRequest r) => r.Path.StartsWithSegments("/Admin") ? "/Admin/Login" : "/Account/Login";
        o.Events.OnRedirectToLogin = ctx =>
        {
            var target = LoginFor(ctx.Request) + "?ReturnUrl=" + Uri.EscapeDataString(ctx.Request.Path + ctx.Request.QueryString);
            if (ctx.Request.Path.StartsWithSegments("/Me/api")) ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else ctx.Response.Redirect(target);
            return Task.CompletedTask;
        };
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/Me/api")) ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            else ctx.Response.Redirect(LoginFor(ctx.Request) + "?ReturnUrl=" + Uri.EscapeDataString(ctx.Request.Path + ctx.Request.QueryString));
            return Task.CompletedTask;
        };
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var id = ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var stamp = ctx.Principal?.FindFirstValue("stamp");
            var valid = false;
            if (int.TryParse(id, out var uid))
            {
                if (ctx.Principal!.HasClaim(Kinds.Claim, Kinds.Member))
                {
                    var account = await ctx.HttpContext.RequestServices.GetRequiredService<AccountService>().FindAsync(uid);
                    valid = account is { IsDisabled: false, EmailVerifiedAt: not null } && account.SecurityStamp.ToString() == stamp;
                }
                else
                {
                    var user = await ctx.HttpContext.RequestServices.GetRequiredService<AdminUserService>().FindAsync(uid);
                    valid = user is not null && user.SecurityStamp.ToString() == stamp;
                }
            }
            if (!valid)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });
builder.Services.AddAuthorization(o =>
{
    // Cookies issued before accounts existed carry no kind claim: they were admin cookies.
    o.AddPolicy(Kinds.AdminPolicy, p => p.RequireAuthenticatedUser().RequireAssertion(c => !c.User.HasClaim(Kinds.Claim, Kinds.Member)));
    o.AddPolicy(Kinds.MemberPolicy, p => p.RequireAuthenticatedUser().RequireClaim(Kinds.Claim, Kinds.Member));
});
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
    o.Conventions.AuthorizeFolder("/Admin", Kinds.AdminPolicy);
    o.Conventions.AuthorizeFolder("/Me", Kinds.MemberPolicy);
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
    o.RequestCultureProviders = [new CookieRequestCultureProvider(), new SurveyCultureProvider()];
});

// Secure-only cookies mean an https-only site: plain http gets a permanent redirect (see pipeline).
builder.Services.AddHttpsRedirection(o => { o.RedirectStatusCode = StatusCodes.Status308PermanentRedirect; o.HttpsPort = 443; });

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
        else ctx.HttpContext.Response.Headers.RetryAfter = "2"; // concurrency bulkhead full: try again shortly
        ctx.HttpContext.RequestServices.GetRequiredService<AppMetrics>().RateLimited(SensitivePolicy(ctx.HttpContext.Request) ?? "general");
        return ValueTask.CompletedTask;
    };
    // Bulkhead: password hashing (PBKDF2, ~75 ms of CPU each) may use at most one core's worth of workers at a time.
    // A sign-up or login flood then queues behind itself instead of starving people answering surveys.
    // Global rather than per IP, and on even when per-IP limits are off.
    var hashing = PartitionedRateLimiter.Create<HttpContext, string>(ctx => SensitivePolicy(ctx.Request) is "login" or "account"
        ? RateLimitPartition.GetConcurrencyLimiter("hash", _ => new ConcurrencyLimiterOptions
            { PermitLimit = rateLimits.HashingConcurrency, QueueLimit = rateLimits.HashingQueue, QueueProcessingOrder = QueueProcessingOrder.OldestFirst })
        : RateLimitPartition.GetNoLimiter("none"));
    if (!rateLimits.Enabled) { o.GlobalLimiter = hashing; return; }
    var general = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        // The second pass that renders the "too many requests" page must not be refused as well, or the page is blank.
        ctx.Request.Path.StartsWithSegments("/health") || IsStaticAsset(ctx.Request) || ctx.Features.Get<IStatusCodeReExecuteFeature>() is not null
            ? RateLimitPartition.GetNoLimiter("exempt")
            : RateLimitPartition.GetFixedWindowLimiter("g:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.GeneralPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    var sensitive = PartitionedRateLimiter.Create<HttpContext, string>(ctx => SensitivePolicy(ctx.Request) switch
    {
        "submit" => RateLimitPartition.GetFixedWindowLimiter("s:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.SubmitPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }),
        "login" => RateLimitPartition.GetFixedWindowLimiter("l:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.LoginPer15Minutes, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 }),
        "account" => RateLimitPartition.GetFixedWindowLimiter("a:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.AccountPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }),
        "respond" => RateLimitPartition.GetFixedWindowLimiter("r:" + ClientKey(ctx), _ => new FixedWindowRateLimiterOptions
            { PermitLimit = rateLimits.RespondPerHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 }),
        _ => RateLimitPartition.GetNoLimiter("none"),
    });
    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(general, sensitive, hashing);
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
    .ConfigureResource(r => r.AddService("survey-system", serviceVersion: AppVersion.Value, serviceInstanceId: Environment.MachineName))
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
await Showcase.EnsureOnStartupAsync(app);

app.Logger.LogInformation("Survey System {AppVersion} starting in {Environment}", AppVersion.Value, app.Environment.EnvironmentName);

// ---------- Pipeline ----------
// Body limit per request, whatever the server: under IIS in-process hosting (MonsterASP) the Kestrel limit
// above does not apply and IIS would accept 30 MB.
app.Use((ctx, next) =>
{
    var body = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (body is { IsReadOnly: false }) body.MaxRequestBodySize = 64 * 1024;
    return next();
});
app.UseForwardedHeaders();
// With Security:CookieSecure=Always the antiforgery and auth cookies refuse plain http (a 500 on every
// form page). Redirect instead. Health and metrics stay reachable over http for local probes.
if (cookieSecure == CookieSecurePolicy.Always)
    app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/health") && !ctx.Request.Path.StartsWithSegments("/metrics"),
        b => b.UseHttpsRedirection());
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

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    // The release that is answering, so a deploy can be confirmed from outside.
    ResponseWriter = (ctx, report) => ctx.Response.WriteAsJsonAsync(new { status = report.Status.ToString(), version = AppVersion.Value }),
});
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
}).RequireAuthorization(Kinds.AdminPolicy);

app.MapPost("/Account/Logout", async (HttpContext ctx) =>
{
    await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.LocalRedirect("/");
}).RequireAuthorization(Kinds.MemberPolicy);

app.MapFormsEndpoints();
app.MapSiteFiles();
app.MapGet("/demo", async (Showcase showcase, CancellationToken ct) =>
    await showcase.PublicIdAsync(ct) is { } id ? Results.Redirect($"/s/{id}") : Results.NotFound());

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
}).RequireAuthorization(Kinds.AdminPolicy);

await app.RunAsync();
return 0;

static string ClientKey(HttpContext ctx) => ClientAddress.Key(ctx.Connection.RemoteIpAddress);

static bool IsStaticAsset(HttpRequest r) =>
    r.Path.StartsWithSegments("/css") || r.Path.StartsWithSegments("/js") || r.Path.StartsWithSegments("/fonts") ||
    r.Path.StartsWithSegments("/img") || r.Path.Equals("/favicon.ico");

static string? SensitivePolicy(HttpRequest r)
{
    if (!HttpMethods.IsPost(r.Method)) return null;
    var p = r.Path.Value?.TrimEnd('/') ?? "";
    if (p.Equals("/skills", StringComparison.OrdinalIgnoreCase)) return "submit";
    if (p.StartsWith("/Admin/Login", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/Admin/TwoFactor", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/Account/Login", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/Account/TwoFactor", StringComparison.OrdinalIgnoreCase) ||
        // These also check a password or a code, so a stolen session cannot be used to guess it.
        p.StartsWith("/Me/Settings", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/Admin/Security", StringComparison.OrdinalIgnoreCase)) return "login";
    if (p.StartsWith("/Account/Register", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/Account/Forgot", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/Account/Reset", StringComparison.OrdinalIgnoreCase) ||
        p.StartsWith("/Account/CheckEmail", StringComparison.OrdinalIgnoreCase) ||
        (p.StartsWith("/s/", StringComparison.OrdinalIgnoreCase) && p.EndsWith("/report", StringComparison.OrdinalIgnoreCase))) return "account";
    if (p.StartsWith("/s/", StringComparison.OrdinalIgnoreCase)) return "respond";
    return null;
}

public partial class Program;
