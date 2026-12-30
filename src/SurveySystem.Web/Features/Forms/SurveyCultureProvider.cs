using Microsoft.AspNetCore.Localization;

namespace SurveySystem.Web.Features.Forms;

/// <summary>
/// Shows the pages around a survey (buttons, messages, text direction) in the survey's own language when it has only
/// one. Runs after the language cookie, so a visitor's own choice wins. Elsewhere the site default applies.
/// </summary>
public sealed class SurveyCultureProvider : RequestCultureProvider
{
    public override async Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        if (!httpContext.Request.Path.StartsWithSegments("/s", out var rest)) return null;
        var publicId = rest.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var languages = await httpContext.RequestServices.GetRequiredService<SurveyStore>().LanguagesAsync(publicId, httpContext.RequestAborted);
        return languages is [var only] ? new ProviderCultureResult(only) : null;
    }
}
