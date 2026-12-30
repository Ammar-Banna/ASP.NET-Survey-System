using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Account;

public class RegisterModel(AccountRegistration accounts, IOptions<PlatformOptions> platform, TurnstileVerifier captcha) : PageModel
{
    [BindProperty] public string? DisplayName { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string? ConfirmPassword { get; set; }
    [BindProperty] public string? Website { get; set; }
    /// <summary>"I am 13 or older and accept the terms."</summary>
    [BindProperty] public bool AcceptTerms { get; set; }
    public int MinimumAge => platform.Value.MinimumAge;
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public Dictionary<string, string> Errors { get; private set; } = [];
    public int MaxSurveys => platform.Value.MaxSurveysPerAccount;
    public bool RegistrationOpen => platform.Value.RegistrationOpen;
    public bool Captcha => captcha.Enabled;
    public string CaptchaSiteKey => captcha.SiteKey;

    public override void OnPageHandlerExecuting(Microsoft.AspNetCore.Mvc.Filters.PageHandlerExecutingContext context)
    {
        if (captcha.Enabled) TurnstileVerifier.AllowOn(HttpContext);
    }

    public IActionResult OnGet() => Kinds.IsMember(User) ? LocalRedirect("/Me") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!RegistrationOpen) return Page();
        if (!string.IsNullOrEmpty(Website))
            return RedirectToPage("/Account/CheckEmail"); // honeypot filled: pretend success, store nothing
        if (!await captcha.VerifyAsync(Request.Form[TurnstileVerifier.FormField], HttpContext.Connection.RemoteIpAddress?.ToString(), ct))
        {
            Errors = new() { ["Captcha"] = "Error.Captcha" };
            Password = ConfirmPassword = null;
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return Page();
        }
        // Checked before anything is stored: a typo here would lock the person out of an account they just made.
        var errors = Password != ConfirmPassword ? new Dictionary<string, string> { ["ConfirmPassword"] = "Error.Password.Repeat" }
            : await accounts.RegisterAsync(Email, DisplayName, Password, Loc.CurrentCulture,
            AcceptTerms ? platform.Value.TermsVersion : null, ct);
        if (errors is not null)
        {
            Errors = errors;
            Password = ConfirmPassword = null;
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return Page();
        }
        TempData["CheckEmail"] = InputRulesMask(Email);
        return RedirectToPage("/Account/CheckEmail");
    }

    private static string? InputRulesMask(string? email) => Features.Survey.InputRules.NormalizeEmail(email);

    public string? Error(string field) => Errors.GetValueOrDefault(field);
}
