using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Account;

public class RegisterModel(AccountService accounts, IOptions<PlatformOptions> platform) : PageModel
{
    [BindProperty] public string? DisplayName { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string? Website { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public Dictionary<string, string> Errors { get; private set; } = [];
    public int MaxSurveys => platform.Value.MaxSurveysPerAccount;
    public bool RegistrationOpen => platform.Value.RegistrationOpen;

    public IActionResult OnGet() => Kinds.IsMember(User) ? LocalRedirect("/Me") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!RegistrationOpen) return Page();
        if (!string.IsNullOrEmpty(Website))
            return RedirectToPage("/Account/CheckEmail"); // honeypot filled: pretend success, store nothing
        var errors = await accounts.RegisterAsync(Email, DisplayName, Password, Loc.CurrentCulture, ct);
        if (errors is not null)
        {
            Errors = errors;
            Password = null;
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return Page();
        }
        TempData["CheckEmail"] = InputRulesMask(Email);
        return RedirectToPage("/Account/CheckEmail");
    }

    private static string? InputRulesMask(string? email) => Features.Survey.InputRules.NormalizeEmail(email);

    public string? Error(string field) => Errors.GetValueOrDefault(field);
}
