using System.Reflection;

namespace SurveySystem.Web.Infrastructure;

/// <summary>
/// Fails fast in Production on settings that would otherwise break quietly at run time
/// (e-mail links to example.com, a mail provider without credentials).
/// </summary>
public static class StartupChecks
{
    public static IReadOnlyList<string> Problems(IConfiguration config)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("Survey")))
            problems.Add("ConnectionStrings:Survey is empty.");

        var baseUrl = config["Survey:PublicBaseUrl"];
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            problems.Add("Survey:PublicBaseUrl must be an absolute https:// URL (it is used in e-mailed links).");
        else if (uri.Host.EndsWith("example.com", StringComparison.OrdinalIgnoreCase) || uri.IsLoopback)
            problems.Add($"Survey:PublicBaseUrl still points at {uri.Host}; set the real public address.");

        switch (config["Email:Provider"])
        {
            case "Brevo" when string.IsNullOrWhiteSpace(config["Email:Brevo:ApiKey"]):
                problems.Add("Email:Provider is Brevo but Email:Brevo:ApiKey is empty.");
                break;
            case "Smtp" when string.IsNullOrWhiteSpace(config["Email:Smtp:Host"]):
                problems.Add("Email:Provider is Smtp but Email:Smtp:Host is empty.");
                break;
        }

        if (string.IsNullOrWhiteSpace(config["Captcha:SiteKey"]) != string.IsNullOrWhiteSpace(config["Captcha:SecretKey"]))
            problems.Add("Captcha needs both Captcha:SiteKey and Captcha:SecretKey (or neither).");

        if (config["Security:CookieSecure"] == "SameAsRequest")
            problems.Add("Security:CookieSecure=SameAsRequest is for local http only.");
        return problems;
    }

    public static void ThrowIfInvalid(IConfiguration config, IHostEnvironment env)
    {
        if (!env.IsProduction() || config.GetValue("Startup:SkipChecks", false)) return;
        var problems = Problems(config);
        if (problems.Count > 0)
            throw new InvalidOperationException("Invalid production settings:" + Environment.NewLine + " - " + string.Join(Environment.NewLine + " - ", problems));
    }
}

/// <summary>The running release: informational version with the commit (set at publish via SourceRevisionId).</summary>
public static class AppVersion
{
    public static readonly string Value =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>"1.0.0+<40-char sha>" → "1.0.0 · abc1234": what a person compares with the release tag.</summary>
    public static string Short(string? version)
    {
        if (string.IsNullOrEmpty(version)) return "";
        var plus = version.IndexOf('+');
        if (plus < 0) return version;
        var sha = version[(plus + 1)..];
        return $"{version[..plus]} · {(sha.Length > 7 ? sha[..7] : sha)}";
    }
}
