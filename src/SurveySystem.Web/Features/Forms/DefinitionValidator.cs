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
    public const int MaxTitle = 200, MaxDescription = 2000, MaxQuestionTitle = 500, MaxQuestionDescription = 1000, MaxLabel = 200, MaxThankYou = 1000;
    public static readonly string[] Accents = ["blue", "teal", "violet", "rose", "amber", "slate"];

    public static (FormDefinition? Definition, List<ValidationIssue> Issues) Validate(string? json, PlatformOptions limits, bool forPublish)
    {
        var issues = new List<ValidationIssue>();
        if (string.IsNullOrWhiteSpace(json)) return (null, [new("Builder.Error.Invalid")]);
        if (Encoding.UTF8.GetByteCount(json) > limits.MaxDefinitionBytes) return (null, [new("Builder.Error.TooLarge", Arg: (limits.MaxDefinitionBytes / 1024).ToString(System.Globalization.CultureInfo.InvariantCulture))]);
        FormDefinition def;
        try
        {
            def = FormDefinition.Parse(json);
        }
        catch (JsonException)
        {
            return (null, [new("Builder.Error.Invalid")]);
        }
        Check(def, limits, forPublish, issues);
        return (issues.Count == 0 ? def : null, issues);
    }

    public static List<ValidationIssue> Check(FormDefinition def, PlatformOptions limits, bool forPublish)
    {
        var issues = new List<ValidationIssue>();
        Check(def, limits, forPublish, issues);
        return issues;
    }

    private static void Check(FormDefinition def, PlatformOptions limits, bool forPublish, List<ValidationIssue> issues)
    {
        def.Languages ??= [];
        if (def.SchemaVersion != 1) issues.Add(new("Builder.Error.Invalid"));
        if (def.Languages.Count is < 1 or > 2 || def.Languages.Any(l => l is not ("en" or "ar")) || def.Languages.Distinct().Count() != def.Languages.Count || !def.Languages.Contains(def.Primary))
            issues.Add(new("Builder.Error.Languages"));
        def.Title ??= new();
        def.Settings ??= new();
        def.Sections ??= [];

        Text(def.Title, MaxTitle, issues, null, null);
        Text(def.Description, MaxDescription, issues, null, null);
        Text(def.Settings.ThankYou, MaxThankYou, issues, null, null);
        if (forPublish && string.IsNullOrWhiteSpace(def.T(def.Title, def.Primary))) issues.Add(new("Builder.Error.SurveyTitle"));
        if (def.Settings.Dedup is not (DedupModes.None or DedupModes.Browser or DedupModes.Email)) issues.Add(new("Builder.Error.Invalid"));
        if (!Accents.Contains(def.Settings.Accent)) issues.Add(new("Builder.Error.Invalid"));

        if (def.Sections.Count < 1) issues.Add(new("Builder.Error.NoSections"));
        if (def.Sections.Count > MaxSections) issues.Add(new("Builder.Error.TooManySections", Arg: MaxSections.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        var sectionKeys = new HashSet<string>(StringComparer.Ordinal);
        var questionKeys = new HashSet<string>(StringComparer.Ordinal);
        var questionCount = 0;
        var answerable = 0;
        var sectionIndex = def.Sections.Select((s, i) => (s?.Key ?? "", i)).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().i, StringComparer.Ordinal);

        for (var si = 0; si < def.Sections.Count; si++)
        {
            var section = def.Sections[si];
            if (section is null) { issues.Add(new("Builder.Error.Invalid")); continue; }
            section.Questions ??= [];
            if (!IsKey(section.Key) || !sectionKeys.Add(section.Key)) issues.Add(new("Builder.Error.Key", section.Key));
            Text(section.Title, MaxTitle, issues, section.Key, null);
            Text(section.Description, MaxDescription, issues, section.Key, null);
            if (section.Next is not null && !ValidTarget(section.Next, si, sectionIndex)) issues.Add(new("Builder.Error.Branch", section.Key));

            foreach (var q in section.Questions)
            {
                if (q is null) { issues.Add(new("Builder.Error.Invalid", section.Key)); continue; }
                questionCount++;
                q.Options ??= [];
                q.Rows ??= [];
                q.Title ??= new();
                if (!IsKey(q.Key) || !questionKeys.Add(q.Key)) issues.Add(new("Builder.Error.Key", section.Key, q.Key));
                if (!QuestionTypes.All.Contains(q.Type)) { issues.Add(new("Builder.Error.Type", section.Key, q.Key)); continue; }
                if (q.Answerable) answerable++;
                Text(q.Title, MaxQuestionTitle, issues, section.Key, q.Key);
                Text(q.Description, MaxQuestionDescription, issues, section.Key, q.Key);
                Text(q.Explanation, MaxQuestionDescription, issues, section.Key, q.Key);
                Text(q.MinLabel, MaxLabel, issues, section.Key, q.Key);
                Text(q.MaxLabel, MaxLabel, issues, section.Key, q.Key);
                if (forPublish && string.IsNullOrWhiteSpace(def.T(q.Title, def.Primary))) issues.Add(new("Builder.Error.QuestionTitle", section.Key, q.Key));
                if (q.Points is < 0 or > 100) issues.Add(new("Builder.Error.Points", section.Key, q.Key));
                CheckOptions(def, q, si, sectionIndex, limits, forPublish, issues, section.Key);
                CheckRanges(q, issues, section.Key);
            }
        }
        if (questionCount > limits.MaxQuestions) issues.Add(new("Builder.Error.TooManyQuestions", Arg: limits.MaxQuestions.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (forPublish && answerable == 0) issues.Add(new("Builder.Error.NoQuestions"));
    }

    private static void CheckOptions(FormDefinition def, FormQuestion q, int si, Dictionary<string, int> sectionIndex, PlatformOptions limits, bool forPublish,
                                     List<ValidationIssue> issues, string sk)
    {
        if (!QuestionTypes.HasOptions(q.Type))
        {
            if (q.Options.Count > 0 || q.Rows.Count > 0) { q.Options.Clear(); q.Rows.Clear(); } // drop leftovers after a type change
            return;
        }
        var max = q.Type switch { QuestionTypes.Duel => 5, QuestionTypes.Ranking => 10, QuestionTypes.Matrix => 7, _ => limits.MaxOptions };
        if (q.Options.Count > max) issues.Add(new("Builder.Error.TooManyOptions", sk, q.Key, max.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (forPublish && q.Options.Count < 2) issues.Add(new("Builder.Error.FewOptions", sk, q.Key));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in q.Options)
        {
            if (o is null) { issues.Add(new("Builder.Error.Invalid", sk, q.Key)); continue; }
            o.Label ??= new();
            if (!IsKey(o.Key) || !keys.Add(o.Key)) issues.Add(new("Builder.Error.Key", sk, q.Key));
            Text(o.Label, MaxLabel, issues, sk, q.Key);
            if (forPublish && string.IsNullOrWhiteSpace(def.T(o.Label, def.Primary))) issues.Add(new("Builder.Error.OptionLabel", sk, q.Key));
            if (o.Goto is not null && (!QuestionTypes.CanBranch(q.Type) || !ValidTarget(o.Goto, si, sectionIndex))) issues.Add(new("Builder.Error.Branch", sk, q.Key));
            if (o.Correct && !QuestionTypes.CanScore(q.Type)) o.Correct = false;
        }
        if (q.Type == QuestionTypes.Matrix)
        {
            if (q.Rows.Count > limits.MaxMatrixRows) issues.Add(new("Builder.Error.TooManyRows", sk, q.Key, limits.MaxMatrixRows.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (forPublish && q.Rows.Count < 1) issues.Add(new("Builder.Error.FewRows", sk, q.Key));
            var rowKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in q.Rows)
            {
                if (r is null) { issues.Add(new("Builder.Error.Invalid", sk, q.Key)); continue; }
                r.Label ??= new();
                if (!IsKey(r.Key) || !rowKeys.Add(r.Key)) issues.Add(new("Builder.Error.Key", sk, q.Key));
                Text(r.Label, MaxLabel, issues, sk, q.Key);
                if (forPublish && string.IsNullOrWhiteSpace(def.T(r.Label, def.Primary))) issues.Add(new("Builder.Error.OptionLabel", sk, q.Key));
            }
        }
        else if (q.Rows.Count > 0) q.Rows.Clear();

        if (q.Type == QuestionTypes.Multi)
        {
            var count = q.Options.Count;
            if (q.MinPicks is < 0 || q.MaxPicks is < 1 || q.MinPicks > count || q.MaxPicks > Math.Max(count, 1) || q.MinPicks > q.MaxPicks)
                issues.Add(new("Builder.Error.Picks", sk, q.Key));
        }
    }

    private static void CheckRanges(FormQuestion q, List<ValidationIssue> issues, string sk)
    {
        switch (q.Type)
        {
            case QuestionTypes.Scale:
                if (q.Min is not (0 or 1) || q.Max is < 2 or > 11 || q.Max % 1 != 0) issues.Add(new("Builder.Error.Range", sk, q.Key));
                break;
            case QuestionTypes.Rating:
                if (q.Max is < 3 or > 10 || q.Max % 1 != 0) issues.Add(new("Builder.Error.Range", sk, q.Key));
                break;
            case QuestionTypes.Slider:
                if (q.SliderMin >= q.SliderMax || q.SliderStep <= 0 || (q.SliderMax - q.SliderMin) / q.SliderStep > 1000 ||
                    Math.Abs(q.SliderMin) > 1_000_000 || Math.Abs(q.SliderMax) > 1_000_000)
                    issues.Add(new("Builder.Error.Range", sk, q.Key));
                break;
            case QuestionTypes.Number:
                if (q.Min is not null && q.Max is not null && q.Min > q.Max) issues.Add(new("Builder.Error.Range", sk, q.Key));
                break;
        }
    }

    private static bool ValidTarget(string target, int fromIndex, Dictionary<string, int> sectionIndex) =>
        target == "end" || (sectionIndex.TryGetValue(target, out var to) && to > fromIndex); // forward only → no loops

    private static void Text(LocalizedText? text, int max, List<ValidationIssue> issues, string? sk, string? qk)
    {
        if (text is null) return;
        // Bidi overrides and other invisible characters can disguise a survey title or option label (U+202E etc.).
        text.En = FormLogic.StripInvisible(text.En);
        text.Ar = FormLogic.StripInvisible(text.Ar);
        if ((text.En?.Length ?? 0) > max || (text.Ar?.Length ?? 0) > max) issues.Add(new("Builder.Error.TextTooLong", sk, qk, max.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>Keys: 1–16 chars of [a-z0-9_]. They become form field names and SQL VARCHAR(16) values.</summary>
    public static bool IsKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 16) return false;
        foreach (var c in key) if (!(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')) return false;
        return key != "end";
    }
}
