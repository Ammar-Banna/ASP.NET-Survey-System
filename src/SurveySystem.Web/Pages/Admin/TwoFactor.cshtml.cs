using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Admin;

public class TwoFactorModel(AdminUserService users, AuditLog audit) : PageModel
{
    [BindProperty] public string? Code { get; set; }
    public bool Failed { get; private set; }

    public IActionResult OnGet() => AdminSignIn.GetPendingUserId(HttpContext, out _) is null ? RedirectToPage("/Admin/Login") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var userId = AdminSignIn.GetPendingUserId(HttpContext, out var stamp);
        if (userId is null) return RedirectToPage("/Admin/Login");

        var user = await users.FindAsync(userId.Value, ct);
        if (user is null || user.SecurityStamp.ToString() != stamp) { AdminSignIn.ClearPending(HttpContext); return RedirectToPage("/Admin/Login"); }

        if (!await users.VerifyTwoFactorAsync(user.UserID, Code, ct))
        {
            Failed = true;
            Code = null;
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Page();
        }
        AdminSignIn.ClearPending(HttpContext);
        await AdminSignIn.SignInAsync(HttpContext, user);
        await audit.WriteAsync(user.UserName, "login-2fa");
        return LocalRedirect("/Admin");
    }
}
