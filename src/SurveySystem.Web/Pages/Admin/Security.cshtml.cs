using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using QRCoder;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Admin;

public class SecurityModel(AdminUserService users, AuditLog audit, IDataProtectionProvider dp) : PageModel
{
    private ITimeLimitedDataProtector Enrolment => dp.CreateProtector("SurveySystem.Admin.Enrolment.v1").ToTimeLimitedDataProtector();

    public AdminUser CurrentUser { get; private set; } = null!;
    public string? PendingSecretToken { get; private set; }
    public string? ManualKey { get; private set; }
    public string? QrSvgDataUri { get; private set; }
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
        var secret = users.NewTotpSecret();
        ShowEnrolment(secret);
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmTwoFactorAsync(string? token, string? code)
    {
        byte[]? secret = null;
        try { secret = Enrolment.Unprotect(Convert.FromBase64String(token ?? "")); } catch { }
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

    private void ShowEnrolment(byte[] secret)
    {
        PendingSecretToken = Convert.ToBase64String(Enrolment.Protect(secret, TimeSpan.FromMinutes(10)));
        ManualKey = string.Join(' ', Enumerable.Range(0, (Totp.ToBase32(secret).Length + 3) / 4).Select(i => Totp.ToBase32(secret).Skip(i * 4).Take(4)).Select(c => new string(c.ToArray())));
        var uri = Totp.OtpAuthUri("Survey System", CurrentUser.UserName, secret);
        using var data = QRCodeGenerator.GenerateQrCode(uri, QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data).GetGraphic(6);
        QrSvgDataUri = "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg));
    }

    private async Task LoadAsync()
    {
        CurrentUser = (await users.FindAsync(UserId))!;
        Events = await audit.RecentAsync(20);
    }
}
