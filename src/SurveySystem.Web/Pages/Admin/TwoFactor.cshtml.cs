using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Admin;

public class TwoFactorModel(AdminUserService users, AuditLog audit) : PageModel
{
    [BindProperty] public string? Code { get; set; }
    public bool Failed { get; private set; }

    public IActionResult OnGet() => PendingTwoFactor.Admin.Get(HttpContext) is null ? RedirectToPage("/Admin/Login") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (PendingTwoFactor.Admin.Get(HttpContext) is not { } pending) return RedirectToPage("/Admin/Login");
        var user = await users.FindAsync(pending.Id, ct);
        if (user is null || user.SecurityStamp.ToString() != pending.Stamp)
        {
            PendingTwoFactor.Admin.Clear(HttpContext);
            return RedirectToPage("/Admin/Login");
        }

        if (!await users.VerifyTwoFactorAsync(user.UserID, Code, ct))
        {
            Failed = true;
            Code = null;
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Page();
        }
        PendingTwoFactor.Admin.Clear(HttpContext);
        await AdminSignIn.SignInAsync(HttpContext, user);
        await audit.WriteAsync(user.UserName, "login-2fa");
        return LocalRedirect("/Admin");
    }
}
