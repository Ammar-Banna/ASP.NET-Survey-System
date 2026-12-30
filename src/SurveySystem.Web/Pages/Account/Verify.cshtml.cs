using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;

namespace SurveySystem.Web.Pages.Account;

/// <summary>
/// GET only shows a confirm button; the token is consumed on POST. Mail scanners that pre-fetch links
/// (common in corporate mailboxes) therefore can't burn the single-use token before the person clicks.
/// </summary>
public class VerifyModel(AccountRegistration accounts) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Token { get; set; }
    public bool Pending { get; private set; }

    public void OnGet() => Pending = !string.IsNullOrEmpty(Token) && Token.Length <= 100;

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var (account, resetToken) = await accounts.VerifyEmailAsync(Token, ct);
        if (account is null || account.IsDisabled)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return Page();
        }
        if (resetToken is not null)
        {
            TempData["ChoosePassword"] = true;
            return RedirectToPage("/Account/Reset", new { token = resetToken });
        }
        if (account.TwoFactorEnabled)
        {
            TempData["Flash"] = "Flash.Verified";
            return RedirectToPage("/Account/Login");
        }
        await MemberSignIn.SignInAsync(HttpContext, account, remember: false);
        TempData["Flash"] = "Flash.Verified";
        return LocalRedirect("/Me?welcome=1");
    }
}
