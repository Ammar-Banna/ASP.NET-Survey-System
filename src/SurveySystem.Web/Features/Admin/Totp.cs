using System.Security.Cryptography;
using System.Text;

namespace SurveySystem.Web.Features.Admin;

/// <summary>RFC 6238 TOTP (SHA-1, 6 digits, 30 s) with constant-time comparison.</summary>
public static class Totp
{
    public const int StepSeconds = 30;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static long CurrentStep(DateTimeOffset now) => now.ToUnixTimeSeconds() / StepSeconds;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--) { counter[i] = (byte)(step & 0xff); step >>= 8; }
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secret, counter, hash);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    /// <summary>Returns the matching time step (window ±1) or null. Caller must reject steps already used.</summary>
    public static long? Verify(byte[] secret, string? code, DateTimeOffset now)
    {
        if (code is null) return null;
        // Arabic-Indic and other digits count as their value: Arabic keyboards type them by default.
        code = string.Concat(code.Where(char.IsDigit).Select(d => (int)char.GetNumericValue(d)));
        if (code.Length != 6) return null;
        var current = CurrentStep(now);
        long? match = null;
        for (var s = current - 1; s <= current + 1; s++)
        {
            // Evaluate every candidate (no early exit) to keep timing independent of which step matched.
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, s)), Encoding.ASCII.GetBytes(code)))
                match = s;
        }
        return match;
    }

    public static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder((data.Length + 4) / 5 * 8);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b; bits += 8;
            while (bits >= 5) { sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; }
        }
        if (bits > 0) sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static string OtpAuthUri(string issuer, string account, byte[] secret) =>
        $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(account)}" +
        $"?secret={ToBase32(secret)}&issuer={Uri.EscapeDataString(issuer)}&digits=6&period=30";
}
