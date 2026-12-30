using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;

namespace SurveySystem.Web.Pages.Account;

public class ForgotModel(AccountRegistration accounts) : PageModel
{
    [BindProperty] public string? Email { get; set; }
    public bool Sent { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        await accounts.RequestPasswordResetAsync(Email, ct); // identical response for known and unknown addresses
        Sent = true;
        return Page();
    }
}
