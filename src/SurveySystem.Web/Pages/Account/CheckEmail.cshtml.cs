using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;

namespace SurveySystem.Web.Pages.Account;

public class CheckEmailModel(AccountRegistration accounts) : PageModel
{
    [BindProperty] public string? Email { get; set; }
    public bool Resent { get; private set; }

    public void OnGet() => Email = TempData["CheckEmail"] as string;

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        await accounts.ResendVerificationAsync(Email, ct); // same answer whether or not the address exists
        Resent = true;
        return Page();
    }
}
