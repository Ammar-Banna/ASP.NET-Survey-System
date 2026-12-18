using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Html;

namespace SurveySystem.Web.Localization;

/// <summary>
/// Tiny JSON-backed string localizer (Localization/Strings-{en,ar}.json, embedded).
/// English is the default and the fallback for any missing key.
/// </summary>
public sealed class Loc
{
    public static readonly string[] SupportedCultures = ["en", "ar"];
    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _tables;

    public Loc()
    {
        var asm = Assembly.GetExecutingAssembly();
        var tables = new Dictionary<string, FrozenDictionary<string, string>>();
        foreach (var culture in SupportedCultures)
        {
            var resource = asm.GetManifestResourceNames().Single(n => n.EndsWith($"Strings-{culture}.json", StringComparison.Ordinal));
            using var stream = asm.GetManifestResourceStream(resource)!;
            tables[culture] = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!.ToFrozenDictionary();
        }
        _tables = tables.ToFrozenDictionary();
    }

    public static string CurrentCulture => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? "ar" : "en";
    public static bool IsRtl => CurrentCulture == "ar";

    public string this[string key] => Get(CurrentCulture, key);

    public string this[string key, params object[] args] => string.Format(CultureInfo.CurrentCulture, Get(CurrentCulture, key), args);

    public string Get(string culture, string key)
    {
        if (_tables.TryGetValue(culture, out var t) && t.TryGetValue(key, out var v)) return v;
        if (_tables["en"].TryGetValue(key, out var en)) return en;
        return key; // visible, so missing keys are caught by tests
    }

    public IEnumerable<string> Keys(string culture) => _tables[culture].Keys;
}
