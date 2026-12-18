using System.Globalization;

namespace SurveySystem.Web.Localization;

/// <summary>Human-friendly formatting rules shared by all views.</summary>
public static class Formatting
{
    /// <summary>Unambiguous dates: "18 Dec 2026" / "18 ديسمبر 2026" (Gregorian, month by name).</summary>
    public static string Date(DateTime utc) => utc.ToString("d MMM yyyy", Culture());

    public static string DateTime(DateTime utc) => utc.ToString("d MMM yyyy, HH:mm", Culture()) + " UTC";

    /// <summary>Compact numbers: 950, 1.2K, 12K, 3.4M — no fractions that carry no information.</summary>
    public static string Compact(long n)
    {
        static string F(double v, string unit) => (v >= 10 ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.#", CultureInfo.InvariantCulture)) + unit;
        var abs = Math.Abs(n);
        return abs switch
        {
            < 1_000 => n.ToString("N0", CultureInfo.InvariantCulture),
            < 1_000_000 => F(n / 1_000d, "K"),
            < 1_000_000_000 => F(n / 1_000_000d, "M"),
            _ => F(n / 1_000_000_000d, "B"),
        };
    }

    public static string Exact(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Percent change; null when the baseline is zero (never renders NaN% or ∞%).</summary>
    public static double? Change(long current, long previous) => previous == 0 ? null : (current - previous) * 100.0 / previous;

    /// <summary>"Ahmed Al-Qahtani" from "Ahmed Mohammed Saleh Al-Qahtani": first + last for tight spaces.</summary>
    public static string ShortName(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 2 ? fullName : parts[0] + " " + parts[^1];
    }

    private static CultureInfo Culture()
    {
        var c = (CultureInfo)CultureInfo.CurrentCulture.Clone();
        if (c.TwoLetterISOLanguageName == "ar")
        {
            c.DateTimeFormat.Calendar = new GregorianCalendar(GregorianCalendarTypes.Localized);
        }
        return c;
    }
}
