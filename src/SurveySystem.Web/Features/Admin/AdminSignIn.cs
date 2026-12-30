using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace SurveySystem.Web.Features.Admin;

/// <summary>Admin cookie: 30 minutes, gone when the browser closes.</summary>
public static class AdminSignIn
{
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
}

/// <summary>The two kinds of signed-in principal. One cookie scheme; authorization policies check this claim.</summary>
public static class Kinds
{
    public const string Claim = "kind";
    public const string Admin = "admin";
    public const string Member = "member";
    public const string AdminPolicy = "Admin";
    public const string MemberPolicy = "Member";

    public static bool IsMember(ClaimsPrincipal user) => Is(user, Member);
    public static bool IsAdmin(ClaimsPrincipal user) => Is(user, Admin);

    private static bool Is(ClaimsPrincipal user, string kind) => user.Identity?.IsAuthenticated == true && user.HasClaim(Claim, kind);
}
