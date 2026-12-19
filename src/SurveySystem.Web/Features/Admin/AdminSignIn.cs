using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Admin;

/// <summary>Issues the auth cookie and the short-lived "password OK, waiting for 2FA" cookie.</summary>
public static class AdminSignIn
{
    private const string PendingPurpose = "SurveySystem.Admin.Pending2fa.v1";

    public static Task SignInAsync(HttpContext http, AdminUser user)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.UserID.ToString()),
            new Claim(ClaimTypes.Name, user.UserName),
            new Claim("stamp", user.SecurityStamp.ToString()),
            new Claim(Kinds.Claim, Kinds.Admin),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30) });
    }

    private static string PendingCookieName(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<SecurityOptions>>().Value.CookieSecure == "SameAsRequest" ? "pending2fa" : "__Host-pending2fa";

    public static void SetPending(HttpContext http, AdminUser user)
    {
        var protector = http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(PendingPurpose).ToTimeLimitedDataProtector();
        var value = protector.Protect($"{user.UserID}|{user.SecurityStamp}", TimeSpan.FromMinutes(5));
        var secure = PendingCookieName(http).StartsWith("__Host-", StringComparison.Ordinal) || http.Request.IsHttps;
        http.Response.Cookies.Append(PendingCookieName(http), value,
            new CookieOptions { HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = TimeSpan.FromMinutes(5) });
    }

    public static int? GetPendingUserId(HttpContext http, out string? stamp)
    {
        stamp = null;
        if (!http.Request.Cookies.TryGetValue(PendingCookieName(http), out var raw)) return null;
        try
        {
            var protector = http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(PendingPurpose).ToTimeLimitedDataProtector();
            var parts = protector.Unprotect(raw).Split('|');
            stamp = parts[1];
            return int.Parse(parts[0]);
        }
        catch
        {
            return null; // expired or tampered
        }
    }

    public static void ClearPending(HttpContext http) => http.Response.Cookies.Delete(PendingCookieName(http), new CookieOptions { Path = "/", Secure = true });
}

/// <summary>The two kinds of signed-in principal. One cookie scheme; authorization policies check this claim.</summary>
public static class Kinds
{
    public const string Claim = "kind";
    public const string Admin = "admin";
    public const string Member = "member";
    public const string AdminPolicy = "Admin";
    public const string MemberPolicy = "Member";

    public static bool IsMember(System.Security.Claims.ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true && user.HasClaim(Claim, Member);
    public static bool IsAdmin(System.Security.Claims.ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true && user.HasClaim(Claim, Admin);
}
