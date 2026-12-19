using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;

namespace SurveySystem.Web.Pages.Account;

public class TwoFactorModel(AccountService accounts) : PageModel
{
    [BindProperty] public string? Code { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public bool Failed { get; private set; }

    public IActionResult OnGet() => MemberSignIn.GetPending(HttpContext) is null ? RedirectToPage("/Account/Login") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (MemberSignIn.GetPending(HttpContext) is not { } pending) return RedirectToPage("/Account/Login");
        var account = await accounts.FindAsync(pending.Id, ct);
        if (account is null || account.SecurityStamp.ToString() != pending.Stamp) { MemberSignIn.ClearPending(HttpContext); return RedirectToPage("/Account/Login"); }
        if (!await accounts.VerifyTwoFactorAsync(account.AccountID, Code, ct))
        {
            Failed = true;
            Code = null;
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Page();
        }
        MemberSignIn.ClearPending(HttpContext);
        await MemberSignIn.SignInAsync(HttpContext, account, pending.Remember);
        return LocalRedirect(MemberSignIn.SafeReturnUrl(ReturnUrl));
    }
}
