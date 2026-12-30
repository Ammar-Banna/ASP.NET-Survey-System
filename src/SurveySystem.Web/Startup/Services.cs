using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.WebEncoders;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Startup;

/// <summary>What the container holds. Everything is stateless or per request: nothing pins a visitor to one instance.</summary>
public static class Services
{
    public static void AddSettings(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<SurveyOptions>(config.GetSection("Survey"));
        services.Configure<CachingOptions>(config.GetSection("Caching"));
        services.Configure<RateLimitingOptions>(config.GetSection("RateLimiting"));
        services.Configure<SecurityOptions>(config.GetSection("Security"));
        services.Configure<EmailOptions>(config.GetSection("Email"));
        services.Configure<OutboxOptions>(config.GetSection("Outbox"));
        services.Configure<PlatformOptions>(config.GetSection("Platform"));
        services.Configure<CaptchaOptions>(config.GetSection("Captcha"));
        services.Configure<AlertOptions>(config.GetSection("Alerts"));
    }

    public static void AddFeatures(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddMemoryCache(o => o.SizeLimit = 1_000);
        services.AddSingleton<Db>();
        services.AddSingleton<MigrationRunner>();
        services.AddSingleton<AppMetrics>();
        services.AddSingleton<Loc>();
        services.AddSingleton<StorageGuard>();
        services.AddSingleton<TurnstileVerifier>();
        services.AddHttpClient("turnstile", c => c.Timeout = TimeSpan.FromSeconds(5));

        // Administration and the built-in skills survey
        services.AddSingleton<LookupService>();
        services.AddScoped<SurveyService>();
        services.AddScoped<AdminUserService>();
        services.AddSingleton<ResponsesRepository>();
        services.AddScoped<AuditLog>();
        services.AddScoped<OpsReport>();

        // Member accounts and their surveys
        services.AddSingleton<AccountTokens>();
        services.AddScoped<AccountRegistration>();
        services.AddScoped<AccountService>();
        services.AddScoped<SurveyStore>();
        services.AddScoped<ResponseService>();
        services.AddScoped<QuestionHistory>();
        services.AddScoped<ResultsService>();
        services.AddScoped<ResponseReader>();
        services.AddScoped<PlatformAdmin>();
        services.AddSingleton<Templates>();
        services.AddScoped<Showcase>();

        // Mail and background work
        services.AddHttpClient("brevo", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<IConfiguration>()["Email:Provider"] switch
        {
            "Smtp" => ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp),
            "Brevo" => ActivatorUtilities.CreateInstance<BrevoEmailSender>(sp,
                sp.GetRequiredService<IHttpClientFactory>().CreateClient("brevo")),
            "File" => ActivatorUtilities.CreateInstance<FileEmailSender>(sp),
            _ => ActivatorUtilities.CreateInstance<LogEmailSender>(sp),
        });
        services.AddSingleton<MailComposer>();
        services.AddScoped<OutboxAdmin>();
        services.AddSingleton<OutboxWorker>();
        services.AddSingleton<AdminAlerts>();
        services.AddSingleton<RetentionWorker>();
        services.AddSingleton<ErrorLogWorker>();
    }

    /// <summary>Not for the command line: a migration or an admin command must not start sending mail.</summary>
    public static void AddBackgroundWorkers(this IServiceCollection services)
    {
        services.AddHostedService(sp => sp.GetRequiredService<ErrorLogWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<OutboxWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<RetentionWorker>());
    }

    /// <summary>One key ring in the database, so cookies and form tokens are valid on every instance behind the load balancer.</summary>
    public static void AddSharedKeys(this IServiceCollection services, string connectionString) =>
        services.AddDataProtection()
            .SetApplicationName("SurveySystem")
            .AddKeyManagementOptions(o => o.XmlRepository = new SqlXmlRepository(connectionString));

    public static void AddPages(this IServiceCollection services)
    {
        services.AddRazorPages(o =>
        {
            o.Conventions.AuthorizeFolder("/Admin", Kinds.AdminPolicy);
            o.Conventions.AuthorizeFolder("/Me", Kinds.MemberPolicy);
            o.Conventions.AllowAnonymousToPage("/Admin/Login");
            o.Conventions.AllowAnonymousToPage("/Admin/TwoFactor");
        });

        // Emit Arabic (and all other scripts) as real characters, not &#x...; entities (~40% smaller Arabic pages).
        // HTML-significant characters (<, >, &, quotes) are still always encoded.
        services.Configure<WebEncoderOptions>(o =>
            o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
    }

    /// <summary>English unless the visitor chose Arabic, or the survey they open speaks one language only.</summary>
    public static void AddLanguages(this IServiceCollection services) =>
        services.Configure<RequestLocalizationOptions>(o =>
        {
            var cultures = Loc.SupportedCultures.Select(c => new CultureInfo(c)).ToList();
            o.DefaultRequestCulture = new RequestCulture("en");
            o.SupportedCultures = cultures;
            o.SupportedUICultures = cultures;
            o.RequestCultureProviders = [new CookieRequestCultureProvider(), new SurveyCultureProvider()];
        });

    /// <summary>Trusts X-Forwarded-* only from the configured proxies: anyone else could pretend to be another address.</summary>
    public static void AddProxyAndHttps(this IServiceCollection services, SecurityOptions security)
    {
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = 1;
            foreach (var p in security.KnownProxies) o.KnownProxies.Add(IPAddress.Parse(p));
            foreach (var n in security.KnownNetworks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(n));
        });

        // Secure-only cookies mean an https-only site: plain http gets a permanent redirect (see pipeline).
        services.AddHttpsRedirection(o => { o.RedirectStatusCode = StatusCodes.Status308PermanentRedirect; o.HttpsPort = 443; });
    }
}
