using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Account;

public class LoginModel(AccountService accounts) : PageModel
{
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public bool Remember { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public bool Failed { get; private set; }
    public bool Unverified { get; private set; }

    public IActionResult OnGet() => Kinds.IsMember(User) ? LocalRedirect(MemberSignIn.SafeReturnUrl(ReturnUrl)) : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var result = await accounts.PasswordSignInAsync(Email, Password, ct);
        Password = null;
        switch (result.Outcome)
        {
            case AccountLoginOutcome.Success:
                await MemberSignIn.SignInAsync(HttpContext, result.Account!, Remember);
                return LocalRedirect(MemberSignIn.SafeReturnUrl(ReturnUrl));
            case AccountLoginOutcome.RequiresTwoFactor:
                PendingTwoFactor.Member.Set(HttpContext, result.Account!.AccountID, result.Account.SecurityStamp, Remember);
                return RedirectToPage("/Account/TwoFactor", new { ReturnUrl = MemberSignIn.SafeReturnUrl(ReturnUrl) });
            case AccountLoginOutcome.Unverified:
                Unverified = true;
                TempData["CheckEmail"] = result.Account!.Email;
                Response.StatusCode = StatusCodes.Status403Forbidden;
                return Page();
            default:
                Failed = true;
                Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Page();
        }
    }
}
