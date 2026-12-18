using System.Globalization;
using System.Net.Mail;
using System.Text;

namespace SurveySystem.Web.Features.Survey;

/// <summary>Forgiving input normalisation + strict validation (no regex on user input → no ReDoS).</summary>
public static class InputRules
{
    public const int MaxEmail = 254;
    public const int MaxName = 100;
    public const int MinName = 2;

    /// <summary>Trims, removes accidental inner spaces, and lower-cases the domain. Returns null when invalid.</summary>
    public static string? NormalizeEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var email = new string(raw.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (email.Length > MaxEmail) return null;
        var at = email.LastIndexOf('@');
        if (at <= 0 || at == email.Length - 1 || email.IndexOf('@') != at) return null;
        var domain = email[(at + 1)..];
        if (!domain.Contains('.') || domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains("..")) return null;
        try
        {
            var parsed = new MailAddress(email);
            if (!string.Equals(parsed.Address, email, StringComparison.Ordinal)) return null; // reject "Name <x@y>" forms
        }
        catch (FormatException)
        {
            return null;
        }
        return email[..at] + "@" + domain.ToLowerInvariant();
    }

    /// <summary>Uniqueness key: case-insensitive.</summary>
    public static string EmailKey(string normalizedEmail) => normalizedEmail.ToLowerInvariant();

    /// <summary>Trims, collapses runs of whitespace, NFC-normalises. Returns null when invalid.</summary>
    public static string? NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var sb = new StringBuilder(raw.Length);
        var lastWasSpace = false;
        foreach (var ch in raw.Normalize(NormalizationForm.FormC).Trim())
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            {
                if (ch is '\u200C' or '\u200D') { sb.Append(ch); lastWasSpace = false; } // ZWNJ/ZWJ are legitimate in Arabic/Persian
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }
            if (ch is '<' or '>') return null; // names never contain markup
            sb.Append(ch);
            lastWasSpace = false;
        }
        var name = sb.ToString().Trim();
        var letters = name.Count(char.IsLetter);
        if (name.Length < MinName || name.Length > MaxName || letters < MinName) return null;
        return name;
    }

    /// <summary>Same folding as the FullNameSearch computed column, applied to the search term.</summary>
    public static string FoldForSearch(string term) => term
        .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا')
        .Replace('ة', 'ه').Replace('ى', 'ي').Replace("ـ", "", StringComparison.Ordinal)
        .Trim();

    private const string AccentsFrom = "àáâãäåçèéêëìíîïñòóôõöùúûüýÿ";
    private const string AccentsTo = "aaaaaaceeeeiiiinooooouuuuyy";

    /// <summary>
    /// Folds a typed search term exactly like the SurveyResponses.SearchKey computed column (migration 0004):
    /// lower case, the same 27 Latin accents, Arabic harakat + tatweel removed, Arabic letter variants unified.
    /// Both sides folded identically → the database can compare in a fast binary collation.
    /// </summary>
    public static string SearchKey(string term)
    {
        var folded = FoldForSearch(term.Normalize(System.Text.NormalizationForm.FormC)).ToLowerInvariant();
        var sb = new System.Text.StringBuilder(folded.Length);
        foreach (var ch in folded)
        {
            if (ch is >= '\u064B' and <= '\u0652' or '\u0670') continue; // harakat / superscript alef
            var i = AccentsFrom.IndexOf(ch, StringComparison.Ordinal);
            sb.Append(i >= 0 ? AccentsTo[i] : ch);
        }
        return sb.ToString();
    }

    /// <summary>Escapes LIKE wildcards so a user typing "%" or "_" searches for the literal character.</summary>
    public static string EscapeLike(string term) => term
        .Replace(@"\", @"\\", StringComparison.Ordinal)
        .Replace("%", @"\%", StringComparison.Ordinal)
        .Replace("_", @"\_", StringComparison.Ordinal)
        .Replace("[", @"\[", StringComparison.Ordinal);
}
