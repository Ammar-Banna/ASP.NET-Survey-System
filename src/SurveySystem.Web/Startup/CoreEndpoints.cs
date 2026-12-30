using System.Globalization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Startup;

/// <summary>Endpoints that belong to no single feature: health, language, signing out, the tour and the admin export.</summary>
public static class CoreEndpoints
{
    public static void MapCoreEndpoints(this WebApplication app)
    {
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

        app.MapGet("/demo", async (Showcase showcase, CancellationToken ct) =>
            await showcase.PublicIdAsync(ct) is { } id ? Results.Redirect($"/s/{id}") : Results.NotFound());

        MapLanguageSwitch(app);
        MapSignOut(app);
        MapExport(app);
    }

    private static void MapLanguageSwitch(WebApplication app) =>
        app.MapPost("/culture", ([FromForm] string culture, [FromForm] string? returnUrl, HttpContext ctx) =>
        {
            if (!Loc.SupportedCultures.Contains(culture)) culture = "en";
            ctx.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                new CookieOptions
                {
                    Expires = DateTimeOffset.UtcNow.AddYears(1), IsEssential = true,
                    SameSite = SameSiteMode.Lax, Secure = ctx.Request.IsHttps, HttpOnly = true,
                });
            return Results.LocalRedirect(LocalUrl.IsLocal(returnUrl) ? returnUrl! : "/");
        });

    private static void MapSignOut(WebApplication app)
    {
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
    }

    private static void MapExport(WebApplication app) =>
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
}
