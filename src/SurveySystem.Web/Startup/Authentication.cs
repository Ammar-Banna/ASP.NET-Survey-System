using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Startup;

/// <summary>One sign-in cookie for members and admins, 30 minutes sliding, refused as soon as the security stamp changes.</summary>
public static class Authentication
{
    public static void AddSignIn(this IServiceCollection services, CookieRules cookies)
    {
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = cookies.Prefix + "auth";
                o.Cookie.HttpOnly = true;
                // Lax, so a link from an e-mail or chat opens signed in. Cross-site POSTs still carry no cookie, and every form has a token.
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = cookies.Secure;
                o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                o.SlidingExpiration = true;
                o.LoginPath = "/Account/Login";
                o.AccessDeniedPath = "/Account/Login";
                o.Events.OnRedirectToLogin = ctx => SendToLogin(ctx, StatusCodes.Status401Unauthorized);
                o.Events.OnRedirectToAccessDenied = ctx => SendToLogin(ctx, StatusCodes.Status403Forbidden);
                o.Events.OnValidatePrincipal = RejectStaleSessionAsync;
            });

        services.AddAuthorization(o =>
        {
            // Cookies issued before accounts existed carry no kind claim: they were admin cookies.
            o.AddPolicy(Kinds.AdminPolicy, p => p.RequireAuthenticatedUser().RequireAssertion(c => !c.User.HasClaim(Kinds.Claim, Kinds.Member)));
            o.AddPolicy(Kinds.MemberPolicy, p => p.RequireAuthenticatedUser().RequireClaim(Kinds.Claim, Kinds.Member));
        });
        services.AddAntiforgery(o =>
        {
            o.Cookie.Name = cookies.Prefix + "af";
            o.Cookie.SecurePolicy = cookies.Secure;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.HeaderName = "X-CSRF-TOKEN";
        });
    }

    /// <summary>Each area sends people to its own sign-in page; the builder's JSON API answers with a status code instead.</summary>
    private static Task SendToLogin(RedirectContext<CookieAuthenticationOptions> ctx, int apiStatus)
    {
        var request = ctx.Request;
        if (request.Path.StartsWithSegments("/Me/api"))
        {
            ctx.Response.StatusCode = apiStatus;
            return Task.CompletedTask;
        }
        var login = request.Path.StartsWithSegments("/Admin") ? "/Admin/Login" : "/Account/Login";
        ctx.Response.Redirect(login + "?ReturnUrl=" + Uri.EscapeDataString(request.Path + request.QueryString));
        return Task.CompletedTask;
    }

    private static async Task RejectStaleSessionAsync(CookieValidatePrincipalContext ctx)
    {
        if (await IsCurrentAsync(ctx.Principal, ctx.HttpContext.RequestServices)) return;
        ctx.RejectPrincipal();
        await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    private static async Task<bool> IsCurrentAsync(ClaimsPrincipal? principal, IServiceProvider services)
    {
        if (!int.TryParse(principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return false;
        var stamp = principal!.FindFirstValue("stamp");
        if (principal!.HasClaim(Kinds.Claim, Kinds.Member))
        {
            var account = await services.GetRequiredService<AccountService>().FindAsync(id);
            return account is { IsDisabled: false, EmailVerifiedAt: not null } && account.SecurityStamp.ToString() == stamp;
        }
        var admin = await services.GetRequiredService<AdminUserService>().FindAsync(id);
        return admin is not null && admin.SecurityStamp.ToString() == stamp;
    }
}
