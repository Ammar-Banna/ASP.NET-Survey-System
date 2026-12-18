using System.Text;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Unit;

public class SecurityPrimitivesTests
{
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory] // RFC 6238 Appendix B (SHA-1), truncated to 6 digits
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void Totp_matches_rfc_vectors(long unix, string expected) =>
        Assert.Equal(expected, Totp.Code(RfcSecret, unix / Totp.StepSeconds));

    [Fact]
    public void Totp_accepts_adjacent_step_and_rejects_others()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = Totp.CurrentStep(now);
        Assert.Equal(step, Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step), now));
        Assert.Equal(step - 1, Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step - 1), now));
        Assert.Null(Totp.Verify(RfcSecret, Totp.Code(RfcSecret, step - 3), now));
        Assert.Null(Totp.Verify(RfcSecret, "12345", now));
        Assert.Null(Totp.Verify(RfcSecret, null, now));
    }

    [Fact]
    public void Totp_secret_uses_csprng_and_is_160_bits()
    {
        var a = Totp.NewSecret(); var b = Totp.NewSecret();
        Assert.Equal(20, a.Length);
        Assert.NotEqual(Convert.ToHexString(a), Convert.ToHexString(b));
    }

    [Theory]
    [InlineData("admin", "ADMIN")]
    [InlineData(" Admin.Ops-1 ", "ADMIN.OPS-1")]
    public void Usernames_normalise(string raw, string expected) => Assert.Equal(expected, AdminUserService.NormalizeUserName(raw));

    [Theory]
    [InlineData("аdmin")]          // Cyrillic 'а' homoglyph
    [InlineData("ad min")]
    [InlineData("ab")]
    [InlineData("ｄｅｍｏ\u0301x")]  // fullwidth + combining mark
    public void Usernames_reject_lookalikes_and_bad_shapes(string raw) => Assert.Null(AdminUserService.NormalizeUserName(raw));

    [Fact]
    public void Usernames_are_rejected_not_truncated_when_too_long() =>
        Assert.Null(AdminUserService.NormalizeUserName(new string('a', 64) + "b"));

    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\")", "\"'=HYPERLINK(\"\"http://evil\"\")\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-2+3", "\"'-2+3\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("Ahmed, Ali", "\"Ahmed, Ali\"")]
    [InlineData("plain", "plain")]
    public void Csv_neutralises_formulas(string raw, string expected) => Assert.Equal(expected, Csv.Field(raw));

    [Fact]
    public void Pii_is_masked_in_logs()
    {
        Assert.Equal("s***@example.com", Pii.MaskEmail("sara@example.com"));
        Assert.DoesNotContain("sara@example.com", Pii.Scrub("550 mailbox sara@example.com unavailable"));
    }
}
