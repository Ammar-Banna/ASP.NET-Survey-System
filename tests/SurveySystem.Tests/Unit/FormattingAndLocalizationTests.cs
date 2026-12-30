using System.Globalization;
using System.Text.RegularExpressions;
using SurveySystem.Web.Localization;

namespace SurveySystem.Tests.Unit;

public class FormattingAndLocalizationTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(950, "950")]
    [InlineData(1_000, "1K")]
    [InlineData(1_250, "1.3K")]
    [InlineData(12_400, "12K")]
    [InlineData(999_950, "1M")]
    [InlineData(3_400_000, "3.4M")]
    public void Compact_numbers_drop_noise(long n, string expected) => Assert.Equal(expected, Formatting.Compact(n));

    [Fact]
    public void Change_is_null_without_baseline_never_NaN()
    {
        Assert.Null(Formatting.Change(5, 0));
        Assert.Equal(100, Formatting.Change(10, 5));
    }

    [Fact]
    public void Long_names_shorten_to_first_and_family() =>
        Assert.Equal("Abdulrahman Al-Otaibi", Formatting.ShortName("Abdulrahman bin Abdullah bin Saleh Al-Otaibi"));

    [Fact]
    public void Dates_use_month_names_and_gregorian_calendar_in_arabic()
    {
        var d = new DateTime(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en");
            Assert.Equal("18 Dec 2026", Formatting.Date(d));
            CultureInfo.CurrentCulture = new CultureInfo("ar");
            var ar = Formatting.Date(d);
            Assert.Contains("ديسمبر", ar);
            Assert.Contains("2026", ar);
        }
        finally { CultureInfo.CurrentCulture = prev; }
    }

    [Fact]
    public void English_and_Arabic_have_identical_keys()
    {
        var loc = new Loc();
        var en = loc.Keys("en").ToHashSet();
        var ar = loc.Keys("ar").ToHashSet();
        Assert.Empty(en.Except(ar));
        Assert.Empty(ar.Except(en));
    }

    [Fact]
    public void Every_key_used_in_source_exists()
    {
        var loc = new Loc();
        var keys = loc.Keys("en").ToHashSet();
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SurveySystem.Web"));
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs*", SearchOption.AllDirectories).Where(f => !f.Contains("/obj/") && !f.Contains("/bin/")))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, "L\\[\"([A-Za-z0-9.]+)\"|\"((?:Error|Flash|Email|TwoFactor|Security)\\.[A-Za-z0-9.]+)\""))
            {
                var key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!keys.Contains(key)) missing.Add($"{Path.GetFileName(file)}: {key}");
            }
        }
        Assert.Empty(missing);
    }

    [Fact]
    public void Format_placeholders_match_between_languages()
    {
        var loc = new Loc();
        foreach (var key in loc.Keys("en"))
        {
            var en = Regex.Matches(loc.Get("en", key), @"\{\d\}").Select(m => m.Value).Order();
            var ar = Regex.Matches(loc.Get("ar", key), @"\{\d\}").Select(m => m.Value).Order();
            Assert.True(en.SequenceEqual(ar), $"placeholder mismatch in {key}");
        }
    }
}
