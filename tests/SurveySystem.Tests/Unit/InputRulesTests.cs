using SurveySystem.Web.Features.Survey;

namespace SurveySystem.Tests.Unit;

public class InputRulesTests
{
    [Theory]
    [InlineData("  Sara@Example.COM ", "Sara@example.com")]      // trims, lower-cases domain only
    [InlineData("sara @example.com", "sara@example.com")]         // forgiving: accidental inner space
    [InlineData("a.b+tag@sub.example.sa", "a.b+tag@sub.example.sa")]
    public void Email_is_normalised(string raw, string expected) => Assert.Equal(expected, InputRules.NormalizeEmail(raw));

    [Theory]
    [InlineData("")]
    [InlineData("no-at-sign")]
    [InlineData("a@b")]                         // no dot in domain
    [InlineData("a@@b.com")]
    [InlineData("Name <a@b.com>")]              // display-name form is not an address
    [InlineData("a@b..com")]
    [InlineData("a@.b.com")]
    public void Email_rejects_invalid(string raw) => Assert.Null(InputRules.NormalizeEmail(raw));

    [Fact]
    public void Email_rejects_overlong_instead_of_truncating() =>
        Assert.Null(InputRules.NormalizeEmail(new string('a', 250) + "@example.com"));

    [Fact]
    public void Email_check_is_linear_on_hostile_input()
    {
        // ReDoS guard: no regex is used; a 100k-char adversarial string must be handled instantly.
        var evil = string.Concat(Enumerable.Repeat("a.", 50_000)) + "@";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(InputRules.NormalizeEmail(evil));
        Assert.True(sw.ElapsedMilliseconds < 200, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData("  Ahmed    Al-Qahtani ", "Ahmed Al-Qahtani")]
    [InlineData("فاطمة\u200Cالزهراني", "فاطمة\u200Cالزهراني")]          // ZWNJ kept (legitimate in Arabic script)
    [InlineData("Ahmed\u0000\u202EAli", "AhmedAli")]                   // control + bidi override stripped
    public void Name_is_normalised(string raw, string expected) => Assert.Equal(expected, InputRules.NormalizeName(raw));

    [Theory]
    [InlineData("A")]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("12")]
    public void Name_rejects_invalid(string raw) => Assert.Null(InputRules.NormalizeName(raw));

    [Fact]
    public void Like_wildcards_are_escaped() => Assert.Equal(@"100\% \_x\[", InputRules.EscapeLike("100% _x["));

    [Fact]
    public void Search_key_folds_case_accents_harakat_and_variants()
    {
        Assert.Equal("jose muller", InputRules.SearchKey("JOSÉ Müller"));
        Assert.Equal("محمد ابراهيم", InputRules.SearchKey("مُحَمَّد إبراهيم"));
        Assert.Equal("فاطمه", InputRules.SearchKey("فاطمـة"));
        Assert.Equal("jose", InputRules.SearchKey("jose\u0301")); // decomposed é → composed → folded
    }

    [Fact]
    public void Arabic_variants_fold_for_search() => Assert.Equal("ابراهيم فاطمه علي", InputRules.FoldForSearch("إبراهيم فاطمة علـى"));
}
