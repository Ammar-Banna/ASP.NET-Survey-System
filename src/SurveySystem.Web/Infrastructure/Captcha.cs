using Microsoft.Extensions.Options;

namespace SurveySystem.Web.Infrastructure;

/// <summary>Cloudflare Turnstile on sign-up (D-13). Off until both keys are configured.</summary>
public sealed class CaptchaOptions
{
    public string SiteKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public bool Enabled => !string.IsNullOrWhiteSpace(SiteKey) && !string.IsNullOrWhiteSpace(SecretKey);
}

public sealed class TurnstileVerifier(IHttpClientFactory http, IOptions<CaptchaOptions> options, ILogger<TurnstileVerifier> logger)
{
    public const string Origin = "https://challenges.cloudflare.com";
    public const string FormField = "cf-turnstile-response";
    private const string CspItem = "csp:turnstile";

    public bool Enabled => options.Value.Enabled;
    public string SiteKey => options.Value.SiteKey;

    /// <summary>Lets this one response load the widget: its script and frame come from Cloudflare.</summary>
    public static void AllowOn(HttpContext context) => context.Items[CspItem] = true;
    public static bool IsAllowed(HttpContext context) => context.Items.ContainsKey(CspItem);

    /// <summary>
    /// Checks the widget's token with Cloudflare. Fails closed: if Cloudflare cannot be reached the sign-up is
    /// refused with "try again", because failing open would let a bot flood through during any outage.
    /// </summary>
    public async Task<bool> VerifyAsync(string? token, string? remoteIp, CancellationToken ct)
    {
        if (!Enabled) return true;
        if (string.IsNullOrEmpty(token) || token.Length > 2048) return false;
        try
        {
            var fields = new Dictionary<string, string> { ["secret"] = options.Value.SecretKey, ["response"] = token };
            if (!string.IsNullOrEmpty(remoteIp)) fields["remoteip"] = remoteIp;
            using var res = await http.CreateClient("turnstile").PostAsync(Origin + "/turnstile/v0/siteverify", new FormUrlEncodedContent(fields), ct);
            if (!res.IsSuccessStatusCode) { logger.LogWarning("Turnstile verification answered {Status}", (int)res.StatusCode); return false; }
            var body = await res.Content.ReadFromJsonAsync<Result>(ct);
            return body?.Success == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "Turnstile verification unavailable");
            return false;
        }
    }

    private sealed record Result([property: System.Text.Json.Serialization.JsonPropertyName("success")] bool Success);
}
