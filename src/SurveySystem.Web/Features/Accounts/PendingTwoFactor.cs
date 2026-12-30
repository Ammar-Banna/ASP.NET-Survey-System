using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

/// <summary>
/// The five-minute cookie between "the password was right" and "the code was right". Members and admins each have their
/// own cookie and key, so one can never stand in for the other.
/// </summary>
public sealed class PendingTwoFactor(string cookieName, string purpose)
{
    public static readonly PendingTwoFactor Member = new("m-pending2fa", "SurveySystem.Account.Pending2fa.v1");
    public static readonly PendingTwoFactor Admin = new("pending2fa", "SurveySystem.Admin.Pending2fa.v1");

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public sealed record Login(int Id, string Stamp, bool Remember);

    public void Set(HttpContext http, int id, Guid stamp, bool remember = false)
    {
        var name = CookieName(http);
        http.Response.Cookies.Append(name, Protector(http).Protect($"{id}|{stamp}|{(remember ? 1 : 0)}", Lifetime), new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = Lifetime,
            Secure = name.StartsWith("__Host-", StringComparison.Ordinal) || http.Request.IsHttps,
        });
    }

    /// <summary>Null when there is no such cookie, or it expired or was tampered with.</summary>
    public Login? Get(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(CookieName(http), out var raw)) return null;
        try
        {
            var parts = Protector(http).Unprotect(raw).Split('|');
            return new Login(int.Parse(parts[0], CultureInfo.InvariantCulture), parts[1], parts[2] == "1");
        }
        catch
        {
            return null;
        }
    }

    public void Clear(HttpContext http) => http.Response.Cookies.Delete(CookieName(http), new CookieOptions { Path = "/", Secure = true });

    private string CookieName(HttpContext http) =>
        CookieRules.From(http.RequestServices.GetRequiredService<IOptions<SecurityOptions>>().Value).Prefix + cookieName;

    private ITimeLimitedDataProtector Protector(HttpContext http) =>
        http.RequestServices.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose).ToTimeLimitedDataProtector();
}
