using System.Text;
using Microsoft.AspNetCore.DataProtection;
using QRCoder;
using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Features.Accounts;

/// <summary>What the set-up page shows: the QR code, the key to type by hand, and the secret (encrypted) for the next request.</summary>
public sealed record TwoFactorEnrolment(string Token, string ManualKey, string QrSvgDataUri)
{
    public const string MemberPurpose = "SurveySystem.Account.Enrolment.v1";
    public const string AdminPurpose = "SurveySystem.Admin.Enrolment.v1";

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public static TwoFactorEnrolment For(IDataProtectionProvider dataProtection, string purpose, string account, byte[] secret)
    {
        using var data = QRCodeGenerator.GenerateQrCode(Totp.OtpAuthUri("Survey System", account, secret), QRCodeGenerator.ECCLevel.M);
        var svg = new SvgQRCode(data).GetGraphic(6);
        return new TwoFactorEnrolment(
            Convert.ToBase64String(Protector(dataProtection, purpose).Protect(secret, Lifetime)),
            string.Join(' ', Totp.ToBase32(secret).Chunk(4).Select(group => new string(group))),
            "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)));
    }

    /// <summary>The secret inside a posted token, or null when it is too old or not ours.</summary>
    public static byte[]? ReadSecret(IDataProtectionProvider dataProtection, string purpose, string? token)
    {
        try
        {
            return Protector(dataProtection, purpose).Unprotect(Convert.FromBase64String(token ?? ""));
        }
        catch
        {
            return null;
        }
    }

    private static ITimeLimitedDataProtector Protector(IDataProtectionProvider dataProtection, string purpose) =>
        dataProtection.CreateProtector(purpose).ToTimeLimitedDataProtector();
}
