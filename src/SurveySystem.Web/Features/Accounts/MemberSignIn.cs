using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

/// <summary>Member cookie: 12 h sliding, or 14 days persistent with "keep me signed in".</summary>
public static class MemberSignIn
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan RememberLifetime = TimeSpan.FromDays(14);

    public static int Id(ClaimsPrincipal user) =>
        int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);

    public static Task SignInAsync(HttpContext http, Account account, bool remember)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, account.AccountID.ToString(CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Name, account.DisplayName),
            new Claim(ClaimTypes.Email, account.Email),
            new Claim("stamp", account.SecurityStamp.ToString()),
            new Claim(Kinds.Claim, Kinds.Member),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties
            {
                IsPersistent = remember,
                ExpiresUtc = DateTimeOffset.UtcNow.Add(remember ? RememberLifetime : SessionLifetime),
                AllowRefresh = true,
            });
    }

    /// <summary>Re-issues the cookie after a profile or security change, keeping "keep me signed in" as the person chose it.</summary>
    public static async Task RefreshAsync(HttpContext http, Account account)
    {
        var current = await http.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        await SignInAsync(http, account, remember: current.Properties?.IsPersistent == true);
    }

    /// <summary>Only local paths: no open redirect.</summary>
    public static string SafeReturnUrl(string? returnUrl, string fallback = "/Me") =>
        LocalUrl.IsLocal(returnUrl) && returnUrl!.Length < 500 ? returnUrl : fallback;
}
