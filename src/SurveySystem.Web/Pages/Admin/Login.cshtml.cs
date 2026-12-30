using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Admin;

public class LoginModel(AdminUserService users, AuditLog audit) : PageModel
{
    [BindProperty] public string? UserName { get; set; }
    [BindProperty] public string? Password { get; set; }
    public bool Failed { get; private set; }

    public IActionResult OnGet() => Kinds.IsAdmin(User) ? LocalRedirect("/Admin") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var result = await users.PasswordSignInAsync(UserName, Password, ct);
        switch (result.Outcome)
        {
            case LoginOutcome.Success:
                await AdminSignIn.SignInAsync(HttpContext, result.User!);
                await audit.WriteAsync(result.User!.UserName, "login");
                return LocalRedirect("/Admin");
            case LoginOutcome.RequiresTwoFactor:
                PendingTwoFactor.Admin.Set(HttpContext, result.User!.UserID, result.User.SecurityStamp);
                return RedirectToPage("/Admin/TwoFactor");
            default:
                Failed = true;
                Password = null;
                Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Page();
        }
    }
}
