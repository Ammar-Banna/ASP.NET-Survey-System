using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Admin;

public class SecurityModel(AdminUserService users, AuditLog audit, IDataProtectionProvider dp) : PageModel
{
    public AdminUser CurrentUser { get; private set; } = null!;
    /// <summary>Set while two-factor sign-in is being switched on.</summary>
    public TwoFactorEnrolment? Enrolment { get; private set; }
    public IReadOnlyList<AuditEvent> Events { get; private set; } = [];
    public string? Message { get; private set; }
    public string? PasswordError { get; private set; }
    public string? TwoFactorError { get; private set; }

    private int UserId => int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public async Task<IActionResult> OnGetAsync() { await LoadAsync(); return Page(); }

    public async Task<IActionResult> OnPostPasswordAsync(string? current, string? next, string? confirm)
    {
        if (next != confirm) PasswordError = "Error.Password.Mismatch";
        else PasswordError = await users.ChangePasswordAsync(UserId, current, next);
        if (PasswordError is null)
        {
            await audit.WriteAsync(User.Identity?.Name, "password-change");
            var user = (await users.FindAsync(UserId))!;
            await AdminSignIn.SignInAsync(HttpContext, user); // re-issue cookie with new stamp; other sessions are signed out
            TempData["Flash"] = "Flash.PasswordChanged";
            return RedirectToPage();
        }
        Response.StatusCode = 422;
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostStartTwoFactorAsync()
    {
        await LoadAsync();
        var secret = Totp.NewSecret();
        ShowEnrolment(secret);
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmTwoFactorAsync(string? token, string? code)
    {
        var secret = TwoFactorEnrolment.ReadSecret(dp, TwoFactorEnrolment.AdminPurpose, token);
        if (secret is null) { TwoFactorError = "Error.Form.Expired"; await LoadAsync(); return Page(); }

        if (!await users.EnableTwoFactorAsync(UserId, secret, code))
        {
            TwoFactorError = "TwoFactor.Failed";
            await LoadAsync();
            ShowEnrolment(secret);
            Response.StatusCode = 422;
            return Page();
        }
        await audit.WriteAsync(User.Identity?.Name, "2fa-enabled");
        await AdminSignIn.SignInAsync(HttpContext, (await users.FindAsync(UserId))!);
        TempData["Flash"] = "Flash.TwoFactorOn";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDisableTwoFactorAsync(string? password, string? code)
    {
        var user = (await users.FindAsync(UserId))!;
        if (!users.CheckPassword(user, password) || !await users.VerifyTwoFactorAsync(UserId, code))
        {
            TwoFactorError = "Security.DisableFailed";
            await LoadAsync();
            Response.StatusCode = 422;
            return Page();
        }
        await users.DisableTwoFactorAsync(UserId);
        await audit.WriteAsync(User.Identity?.Name, "2fa-disabled");
        await AdminSignIn.SignInAsync(HttpContext, (await users.FindAsync(UserId))!);
        TempData["Flash"] = "Flash.TwoFactorOff";
        return RedirectToPage();
    }

    private void ShowEnrolment(byte[] secret) =>
        Enrolment = TwoFactorEnrolment.For(dp, TwoFactorEnrolment.AdminPurpose, CurrentUser.UserName, secret);

    private async Task LoadAsync()
    {
        CurrentUser = (await users.FindAsync(UserId))!;
        Events = await audit.RecentAsync(20);
    }
}
