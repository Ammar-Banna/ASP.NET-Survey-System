using Microsoft.AspNetCore.Http.Features;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Startup;

/// <summary>Server limits and the order in which every request is handled.</summary>
public static class Pipeline
{
    private const int MaxBodyBytes = 64 * 1024; // forms are tiny; reject large bodies early

    public static void LimitRequests(this IWebHostBuilder host) =>
        host.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = MaxBodyBytes;
            k.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
            k.Limits.Http2.MaxStreamsPerConnection = 100; // bounds HTTP/2 rapid-reset style abuse (Kestrel is patched for CVE-2023-44487)
            k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        });

    public static void UsePipeline(this WebApplication app, CookieRules cookies)
    {
        // Body limit per request, whatever the server: under IIS in-process hosting (MonsterASP) the Kestrel limit
        // does not apply and IIS would accept 30 MB.
        app.Use((ctx, next) =>
        {
            var body = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (body is { IsReadOnly: false }) body.MaxRequestBodySize = MaxBodyBytes;
            return next();
        });
        app.UseForwardedHeaders();
        // With Security:CookieSecure=Always the antiforgery and auth cookies refuse plain http (a 500 on every
        // form page). Redirect instead. Health and metrics stay reachable over http for local probes.
        if (cookies.HttpsOnly)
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
    }
}
