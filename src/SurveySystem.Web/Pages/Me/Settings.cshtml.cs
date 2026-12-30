using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using QRCoder;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Pages.Me;

public class SettingsModel(AccountService accounts, IDataProtectionProvider dp) : PageModel
{
    private ITimeLimitedDataProtector Enrolment => dp.CreateProtector("SurveySystem.Account.Enrolment.v1").ToTimeLimitedDataProtector();

    public Features.Accounts.Account Account { get; private set; } = null!;
    public string? ProfileError { get; private set; }
    public string? PasswordError { get; private set; }
    public string? TwoFactorError { get; private set; }
    public string? PendingSecretToken { get; private set; }
    public string? ManualKey { get; private set; }
    public string? QrSvgDataUri { get; private set; }
    public bool DeleteFailed { get; private set; }

    private int Id => MemberSignIn.Id(User);
    private async Task LoadAsync(CancellationToken ct) => Account = (await accounts.FindAsync(Id, ct))!;

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostProfileAsync(string? displayName, CancellationToken ct)
    {
        ProfileError = await accounts.UpdateProfileAsync(Id, displayName, ct);
        await LoadAsync(ct);
        if (ProfileError is not null) { Response.StatusCode = 422; return Page(); }
        await MemberSignIn.RefreshAsync(HttpContext, Account); // refresh the name shown in the header
        TempData["Flash"] = "Flash.SettingsSaved";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPasswordAsync(string? current, string? next, string? confirm, CancellationToken ct)
    {
        PasswordError = next != confirm ? "Error.Password.Repeat" : await accounts.ChangePasswordAsync(Id, current, next, ct);
        await LoadAsync(ct);
        if (PasswordError is not null) { Response.StatusCode = 422; return Page(); }
        await MemberSignIn.RefreshAsync(HttpContext, Account); // new stamp: other sessions are signed out
        TempData["Flash"] = "Flash.PasswordChanged";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostStartTwoFactorAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        ShowEnrolment(Totp.NewSecret());
        return Page();
    }

    private void ShowEnrolment(byte[] secret)
    {
        PendingSecretToken = Convert.ToBase64String(Enrolment.Protect(secret, TimeSpan.FromMinutes(10)));
        ManualKey = Totp.ToBase32(secret);
        using var data = QRCodeGenerator.GenerateQrCode(Totp.OtpAuthUri("Survey System", Account.Email, secret), QRCodeGenerator.ECCLevel.M);
        QrSvgDataUri = "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(new SvgQRCode(data).GetGraphic(6)));
    }

    public async Task<IActionResult> OnPostConfirmTwoFactorAsync(string? token, string? code, CancellationToken ct)
    {
        byte[]? secret = null;
        try { secret = Enrolment.Unprotect(Convert.FromBase64String(token ?? "")); } catch { }
        await LoadAsync(ct);
        if (secret is null) { TwoFactorError = "Error.Form.Expired"; return Page(); }
        if (!await accounts.EnableTwoFactorAsync(Id, secret, code, ct))
        {
            TwoFactorError = "TwoFactor.Failed";
            ShowEnrolment(secret); // same secret: a mistyped code must not force scanning the QR again
            Response.StatusCode = 422;
            return Page();
        }
        await LoadAsync(ct);
        await MemberSignIn.RefreshAsync(HttpContext, Account);
        TempData["Flash"] = "Flash.TwoFactorOn";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDisableTwoFactorAsync(string? password, CancellationToken ct)
    {
        await LoadAsync(ct);
        if (!accounts.CheckPassword(Account, password)) { TwoFactorError = "Error.Password.CurrentWrong"; return Page(); }
        await accounts.DisableTwoFactorAsync(Id, ct);
        await LoadAsync(ct);
        await MemberSignIn.RefreshAsync(HttpContext, Account);
        TempData["Flash"] = "Flash.TwoFactorOff";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? password, CancellationToken ct)
    {
        if (!await accounts.DeleteAsync(Id, password, ct))
        {
            await LoadAsync(ct);
            DeleteFailed = true;
            Response.StatusCode = 422;
            return Page();
        }
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["Flash"] = "Flash.AccountDeleted";
        return LocalRedirect("/");
    }
}
