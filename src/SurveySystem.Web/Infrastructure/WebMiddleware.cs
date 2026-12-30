using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace SurveySystem.Web.Infrastructure;

public static class WebMiddleware
{
    /// <summary>Security headers + no-store on dynamic pages (static assets set their own immutable caching).</summary>
    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            var h = context.Response.Headers;
            h["X-Content-Type-Options"] = "nosniff";
            h["Referrer-Policy"] = "strict-origin-when-cross-origin";
            h["X-Frame-Options"] = "DENY";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=(), interest-cohort=()";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            // Only the sign-up page with CAPTCHA turned on may load Cloudflare's widget script and frame.
            var widget = TurnstileVerifier.IsAllowed(context) ? " " + TurnstileVerifier.Origin : "";
            h["Content-Security-Policy"] =
                $"default-src 'self'; script-src 'self'{widget}; frame-src 'self'{widget}; style-src 'self'; img-src 'self' data:; font-src 'self'; " +
                "connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'self'; object-src 'none'";
            var ct = context.Response.ContentType;
            if (ct is not null && ct.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) && !h.ContainsKey("Cache-Control"))
                h.CacheControl = "no-store, private";
            return Task.CompletedTask;
        });
        await next();
    });

    /// <summary>One structured log line per request: route, status, duration, trace id. No query strings, bodies, or IPs.</summary>
    public static IApplicationBuilder UseRequestLogging(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var sw = Stopwatch.StartNew();
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Request");
        // Every log line written while handling the request carries the release, so errors map to a deploy.
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["AppVersion"] = AppVersion.Value });
        var failed = false;
        try
        {
            await next();
        }
        catch
        {
            failed = true; // the error page sets the status later; until then it still says 200
            throw;
        }
        finally
        {
            var path = context.Request.Path.Value ?? "";
            if (!path.StartsWith("/health", StringComparison.Ordinal) && !path.StartsWith("/metrics", StringComparison.Ordinal))
            {
                var endpoint = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? path;
                var status = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
                var level = status >= 500 ? LogLevel.Error : sw.ElapsedMilliseconds > 1000 ? LogLevel.Warning : LogLevel.Information;
                logger.Log(level, "HTTP {Method} {Route} -> {StatusCode} in {ElapsedMs} ms",
                    context.Request.Method, endpoint, status, sw.ElapsedMilliseconds);
            }
        }
    });

    /// <summary>/metrics requires "Authorization: Bearer {Security:MetricsToken}"; without a configured token it is disabled outside Development.</summary>
    public static IApplicationBuilder UseMetricsGuard(this IApplicationBuilder app, IWebHostEnvironment env) => app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/metrics"))
        {
            var token = context.RequestServices.GetRequiredService<IOptions<SecurityOptions>>().Value.MetricsToken;
            if (string.IsNullOrEmpty(token))
            {
                if (!env.IsDevelopment()) { context.Response.StatusCode = 404; return; }
            }
            else
            {
                var header = context.Request.Headers.Authorization.ToString();
                var expected = Encoding.UTF8.GetBytes("Bearer " + token);
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header), expected))
                {
                    context.Response.StatusCode = 401;
                    return;
                }
            }
        }
        await next();
    });
}
