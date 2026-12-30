namespace SurveySystem.Web.Infrastructure;

/// <summary>Return addresses may only point inside this site: never protocol-relative, never a backslash trick.</summary>
public static class LocalUrl
{
    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') &&
        !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal);
}
