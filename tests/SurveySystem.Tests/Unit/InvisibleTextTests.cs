using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Pages.Shared;

namespace SurveySystem.Tests.Unit;

public class InvisibleTextTests
{
    [Theory]
    [InlineData("Invoice\u202Efdp.exe", "Invoicefdp.exe")]       // right-to-left override disguising a file name
    [InlineData("Pay\u200Bpal", "Paypal")]                       // zero-width space
    [InlineData("a\u2066b\u2069c", "abc")]                       // isolates
    [InlineData("مي\u200Cخواهم", "مي\u200Cخواهم")]               // ZWNJ is real in Arabic-script text
    [InlineData("line one\nline two ", "line one\nline two ")]   // shape kept for the builder
    public void Invisible_characters_are_removed(string raw, string expected) =>
        Assert.Equal(expected, FormLogic.StripInvisible(raw));

    [Fact]
    public void Saved_survey_texts_lose_bidi_overrides()
    {
        var json = FormsRulesTests.BranchingJson.Replace("\"Pets\"", "\"Pets\\u202E\"").Replace("\"Cat\"", "\"C\\u200Bat\"");
        var (def, issues) = DefinitionValidator.Validate(json, new PlatformOptions(), forPublish: true);
        Assert.Empty(issues);
        Assert.Equal("Pets", def!.Title!.En);
        // Ordinal: a culture-aware search treats zero-width characters as ignorable and "finds" them anywhere.
        Assert.DoesNotContain("\u200B", def.ToJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("\\u200B", def.ToJson(), StringComparison.Ordinal);
    }

    [Fact]
    public void Piped_text_is_encoded_before_placeholders_are_added()
    {
        // Template injection: a title is never evaluated, only encoded, and only {{q:key}} becomes a placeholder.
        var def = DefinitionValidator.Validate(FormsRulesTests.BranchingJson, new PlatformOptions(), forPublish: true).Definition!;
        var view = new FormView { Definition = def, Culture = "en" };
        var html = view.Piped(new LocalizedText { En = "<script>x</script>{{q:pet}}{{q:{{q:pet}}}}@{1+1}" }).ToString()!;
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("data-pipe=\"pet\"", html);
        Assert.Contains("@{1+1}", html);
    }
}
