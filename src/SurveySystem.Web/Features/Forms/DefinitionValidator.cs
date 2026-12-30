using System.Globalization;
using System.Text;
using System.Text.Json;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

/// <summary>One problem found in a definition. Code is a string key (Builder.Error.*); Arg fills {0} when present.</summary>
public sealed record ValidationIssue(string Code, string? Section = null, string? Question = null, string? Arg = null);

/// <summary>
/// The single gate every definition passes before it is stored. Drafts get the structural checks (size, counts, keys,
/// types, ranges, branching), so a half-written survey can autosave; publishing adds the content checks
/// (titles and labels filled in, at least one question, choices with at least two options).
/// </summary>
public static class DefinitionValidator
{
    public const int MaxSections = 20;
    public const int MaxTitle = 200, MaxDescription = 2000, MaxThankYou = 1000;
    public const int MaxQuestionTitle = 500, MaxQuestionDescription = 1000, MaxLabel = 200;
    public static readonly string[] Accents = ["blue", "teal", "violet", "rose", "amber", "slate"];

    public static (FormDefinition? Definition, List<ValidationIssue> Issues) Validate(string? json, PlatformOptions limits, bool forPublish)
    {
        if (string.IsNullOrWhiteSpace(json)) return (null, [new("Builder.Error.Invalid")]);
        if (Encoding.UTF8.GetByteCount(json) > limits.MaxDefinitionBytes)
            return (null, [new("Builder.Error.TooLarge", Arg: Text(limits.MaxDefinitionBytes / 1024))]);
        FormDefinition def;
        try
        {
            def = FormDefinition.Parse(json);
        }
        catch (JsonException)
        {
            return (null, [new("Builder.Error.Invalid")]);
        }
        var issues = Check(def, limits, forPublish);
        return (issues.Count == 0 ? def : null, issues);
    }

    /// <summary>Lists the problems and tidies what needs no question: missing parts become empty, invisible characters go.</summary>
    public static List<ValidationIssue> Check(FormDefinition def, PlatformOptions limits, bool forPublish)
    {
        var check = new DefinitionCheck(def, limits, forPublish);
        check.Run();
        return check.Issues;
    }

    internal static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Keys: 1–16 chars of [a-z0-9_]. They become form field names and SQL VARCHAR(16) values.</summary>
    public static bool IsKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 16) return false;
        return key.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_') && key != "end";
    }
}
