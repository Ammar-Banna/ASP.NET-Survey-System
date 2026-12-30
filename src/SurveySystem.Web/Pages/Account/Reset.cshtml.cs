using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;

namespace SurveySystem.Web.Pages.Account;

public class ResetModel(AccountRegistration accounts) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? Token { get; set; }
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string? ConfirmPassword { get; set; }
    /// <summary>Arrived from an e-mail confirmation, not from "forgot password".</summary>
    [BindProperty] public bool Choosing { get; set; }
    public bool TokenValid { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Choosing = TempData["ChoosePassword"] is true;
        TokenValid = await accounts.ResetTokenValidAsync(Token, ct);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        Error = Password != ConfirmPassword ? "Error.Password.Repeat" : await accounts.ResetPasswordAsync(Token, Password, ct);
        if (Error is null)
        {
            TempData["Flash"] = "Flash.PasswordReset";
            return RedirectToPage("/Account/Login");
        }
        TokenValid = Error != "Error.Token.Invalid";
        Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return Page();
    }
}
