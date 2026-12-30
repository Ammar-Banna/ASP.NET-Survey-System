using System.Globalization;
using System.Text;

namespace SurveySystem.Web.Infrastructure;

/// <summary>
/// Drops characters nobody can see but that change how text reads: control characters, bidi overrides (U+202E can
/// disguise a title), private-use and unassigned code points. Works on whole code points, so emoji and rare scripts survive.
/// </summary>
public static class VisibleText
{
    /// <summary>Zero-width joiners stay: Arabic and Persian spelling and joined emoji (families, professions) need them.</summary>
    public static bool IsJoiner(Rune r) => r.Value is 0x200C or 0x200D;

    public static bool IsHidden(Rune r) => !IsJoiner(r) && Rune.GetUnicodeCategory(r) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;

    /// <summary>NFC text without hidden characters, except control characters in <paramref name="keep"/>.</summary>
    public static string Clean(string raw, string keep = "")
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var rune in raw.EnumerateRunes())
            if (!IsHidden(rune) || (rune.IsBmp && keep.Contains((char)rune.Value))) sb.Append(rune);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>At most <paramref name="max"/> UTF-16 units, never cutting an emoji in half.</summary>
    public static string Truncate(string text, int max)
    {
        if (text.Length <= max) return text;
        return text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)];
    }
}
