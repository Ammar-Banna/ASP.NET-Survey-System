using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

/// <summary>Member cookie: 12 h sliding, or 14 days persistent with "keep me signed in". Pending-2FA cookie like admins.</summary>
public static class MemberSignIn
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan RememberLifetime = TimeSpan.FromDays(14);
    private const string PendingPurpose = "SurveySystem.Account.Pending2fa.v1";

    public static int Id(ClaimsPrincipal user) => int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!, System.Globalization.CultureInfo.InvariantCulture);

    public static Task SignInAsync(HttpContext http, Account account, bool remember)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, account.AccountID.ToString(System.Globalization.CultureInfo.InvariantCulture)),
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

    private static string PendingCookieName(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<SecurityOptions>>().Value.CookieSecure == "SameAsRequest" ? "m-pending2fa" : "__Host-m-pending2fa";

    private static ITimeLimitedDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(PendingPurpose).ToTimeLimitedDataProtector();

    public static void SetPending(HttpContext http, Account account, bool remember)
    {
        var value = Protector(http).Protect($"{account.AccountID}|{account.SecurityStamp}|{(remember ? 1 : 0)}", TimeSpan.FromMinutes(5));
        var secure = PendingCookieName(http).StartsWith("__Host-", StringComparison.Ordinal) || http.Request.IsHttps;
        http.Response.Cookies.Append(PendingCookieName(http), value,
            new CookieOptions { HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromMinutes(5) });
    }

    public static (int Id, string Stamp, bool Remember)? GetPending(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(PendingCookieName(http), out var raw)) return null;
        try
        {
            var parts = Protector(http).Unprotect(raw).Split('|');
            return (int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts[1], parts[2] == "1");
        }
        catch
        {
            return null;
        }
    }

    public static void ClearPending(HttpContext http) => http.Response.Cookies.Delete(PendingCookieName(http), new CookieOptions { Path = "/", Secure = true });

    /// <summary>Only local paths, never protocol-relative or backslash tricks: no open redirect.</summary>
    public static string SafeReturnUrl(string? returnUrl, string fallback = "/Me") =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) &&
        !returnUrl.StartsWith("/\\", StringComparison.Ordinal) && returnUrl.Length < 500 ? returnUrl : fallback;
}
