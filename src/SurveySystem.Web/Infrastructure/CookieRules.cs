namespace SurveySystem.Web.Infrastructure;

/// <summary>How the site's own cookies are written: https-only with the __Host- prefix, unless a local setup asks otherwise.</summary>
public sealed record CookieRules(CookieSecurePolicy Secure)
{
    public static CookieRules From(SecurityOptions security) =>
        new(security.CookieSecure == "SameAsRequest" ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always);

    public bool HttpsOnly => Secure == CookieSecurePolicy.Always;
    public string Prefix => HttpsOnly ? "__Host-" : "";
}
