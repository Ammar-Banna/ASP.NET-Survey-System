namespace SurveySystem.Web.Infrastructure;

/// <summary>Masks personal data before it reaches logs.</summary>
public static class Pii
{
    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrEmpty(email)) return "";
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        return email[0] + "***" + email[at..];
    }

    /// <summary>Removes anything that looks like an e-mail address from free text (e.g. SMTP errors).</summary>
    public static string Scrub(string? text, int maxLength = 900)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var parts = text.Split(' ');
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Contains('@')) parts[i] = "[redacted]";
        var result = string.Join(' ', parts);
        return result.Length > maxLength ? result[..maxLength] : result;
    }
}
