using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

/// <summary>One stored answer value (a row of dbo.FormAnswers).</summary>
public sealed record AnswerRow(string QuestionKey, string? OptionKey = null, string? RowKey = null, decimal? Number = null, string? Text = null);

public sealed record ParsedResponse(
    Dictionary<string, List<AnswerRow>> Answers,
    Dictionary<string, string> Errors,
    List<string> VisitedSections,
    int? Score,
    int? MaxScore);

/// <summary>
/// Pure rules for answering a survey, shared by the server and mirrored by respond.js:
/// field names, parsing and validation per question type, the branching path, quiz scoring, piping and time estimates.
/// The server is authoritative: it recomputes the path from the posted answers, enforces "required" only on sections
/// on that path, and throws away answers to sections the respondent skipped.
/// </summary>
public static partial class FormLogic
{
    public const int MaxShortText = 300;
    public const string EmailField = "respondent_email";

    public static string Field(string questionKey) => "a." + questionKey;
    public static string Field(string questionKey, string part) => "a." + questionKey + "." + part;

    /// <summary>All pairs of a this-or-that question, in a fixed order the browser and the server agree on.</summary>
    public static List<(FormOption A, FormOption B)> DuelPairs(FormQuestion q)
    {
        var pairs = new List<(FormOption, FormOption)>();
        for (var gap = 1; gap < q.Options.Count; gap++)          // neighbours first, then wider gaps: the same option rarely appears twice in a row
            for (var i = 0; i + gap < q.Options.Count; i++)
                pairs.Add((q.Options[i], q.Options[i + gap]));
        return pairs;
    }

    public static ParsedResponse Parse(FormDefinition def, IFormCollection form, PlatformOptions limits)
    {
        var raw = new Dictionary<string, List<AnswerRow>>(StringComparer.Ordinal);
        var formatErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var q in def.AllQuestions.Where(q => q.Answerable))
        {
            var (rows, error) = AnswerParser.Parse(q, form, limits);
            if (rows.Count > 0) raw[q.Key] = [.. rows];
            if (error is not null) formatErrors[q.Key] = error;
        }

        var visited = Path(def, raw);
        var answers = new Dictionary<string, List<AnswerRow>>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in def.Sections.Where(s => visited.Contains(s.Key)))
        {
            foreach (var q in section.Questions.Where(q => q.Answerable))
            {
                var rows = raw.GetValueOrDefault(q.Key);
                if (formatErrors.TryGetValue(q.Key, out var formatError)) errors[q.Key] = formatError;
                else if (q.Required && !Complete(q, rows)) errors[q.Key] = HasParts(q) ? "Respond.Error.CompleteAll" : "Respond.Error.Required";
                else if (rows is not null) answers[q.Key] = rows;
            }
        }
        int? score = null, max = null;
        if (def.Settings.Quiz && Score(def, answers, visited) is { Max: > 0 } result) (score, max) = result;
        return new ParsedResponse(answers, errors, visited, score, max);
    }

    /// <summary>Questions with several parts, all of which "required" asks for.</summary>
    private static bool HasParts(FormQuestion q) => q.Type is QuestionTypes.Matrix or QuestionTypes.Duel or QuestionTypes.Ranking;

    private static bool Complete(FormQuestion q, List<AnswerRow>? rows) => rows is not null && q.Type switch
    {
        QuestionTypes.Matrix => q.Rows.All(r => rows.Any(a => a.RowKey == r.Key)),
        QuestionTypes.Duel => rows.Count == DuelPairs(q).Count,
        QuestionTypes.Ranking => rows.Count == q.Options.Count,
        _ => true,
    };

    /// <summary>Sections the respondent passes through, in order, given their answers so far.</summary>
    public static List<string> Path(FormDefinition def, IReadOnlyDictionary<string, List<AnswerRow>> answers)
    {
        var path = new List<string>();
        var index = 0;
        while (index < def.Sections.Count)
        {
            var section = def.Sections[index];
            path.Add(section.Key);
            var target = BranchTarget(section, answers) ?? section.Next;
            if (target == "end") break;
            var next = target is null ? index + 1 : def.Sections.FindIndex(s => s.Key == target);
            if (next <= index) next = index + 1; // validator forbids backward jumps; moving on also guarantees an end
            index = next;
        }
        return path;
    }

    /// <summary>Where the first answered option with a jump leads, or null.</summary>
    private static string? BranchTarget(FormSection section, IReadOnlyDictionary<string, List<AnswerRow>> answers) => section.Questions
        .Where(q => QuestionTypes.CanBranch(q.Type) && answers.TryGetValue(q.Key, out var rows) && rows.Count > 0)
        .Select(q => q.Options.FirstOrDefault(o => o.Key == answers[q.Key][0].OptionKey)?.Goto)
        .FirstOrDefault(target => target is not null);

    public static (int Score, int Max) Score(FormDefinition def, IReadOnlyDictionary<string, List<AnswerRow>> answers, IReadOnlyCollection<string> visited)
    {
        var score = 0;
        var max = 0;
        foreach (var section in def.Sections.Where(s => visited.Contains(s.Key)))
        {
            foreach (var q in section.Questions.Where(q => QuestionTypes.CanScore(q.Type) && q.Options.Any(o => o.Correct)))
            {
                max += q.Points;
                if (IsCorrect(q, answers.GetValueOrDefault(q.Key))) score += q.Points;
            }
        }
        return (score, max);
    }

    public static bool IsCorrect(FormQuestion q, List<AnswerRow>? rows)
    {
        if (rows is null || rows.Count == 0) return false;
        var correct = q.Options.Where(o => o.Correct).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        var picked = rows.Select(r => r.OptionKey!).ToHashSet(StringComparer.Ordinal);
        return correct.SetEquals(picked);
    }

    /// <summary>An answer as stored: visible characters only, NFC, trimmed. Null when nothing is left.</summary>
    public static string? CleanText(string? raw, bool allowNewLines)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = VisibleText.Clean(allowNewLines ? raw : raw.Replace('\n', ' '), keep: "\n").Trim();
        return text.Any(ch => ch is not ('\u200C' or '\u200D') && !char.IsWhiteSpace(ch)) ? text : null;
    }

    /// <summary>Like <see cref="CleanText"/> without trimming, so text being edited in the builder keeps its shape.</summary>
    public static string? StripInvisible(string? raw) => string.IsNullOrEmpty(raw) ? raw : VisibleText.Clean(raw, keep: "\n\t");

    public static string DigitsToAscii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch is >= '\u0660' and <= '\u0669') sb.Append((char)('0' + (ch - '\u0660')));        // Arabic-Indic
            else if (ch is >= '\u06F0' and <= '\u06F9') sb.Append((char)('0' + (ch - '\u06F0')));   // Eastern Arabic-Indic
            else if (ch is '٫') sb.Append('.');
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    public static bool TryNumber(string value, out decimal n) =>
        decimal.TryParse(DigitsToAscii(value), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out n) &&
        Math.Abs(n) < 100_000_000_000_000m;

    /// <summary>Human-readable value of an answer (option labels, formatted numbers).</summary>
    public static string Display(FormDefinition def, FormQuestion q, List<AnswerRow>? rows, string culture)
    {
        if (rows is null || rows.Count == 0) return "";
        string Label(string? key) => def.T(q.Options.FirstOrDefault(o => o.Key == key)?.Label, culture);
        string RowLabel(string? key) => def.T(q.Rows.FirstOrDefault(o => o.Key == key)?.Label, culture);
        var ci = culture == "ar" ? CultureInfo.GetCultureInfo("ar") : CultureInfo.InvariantCulture;
        return q.Type switch
        {
            QuestionTypes.Single or QuestionTypes.Dropdown or QuestionTypes.Multi => string.Join("; ", rows.Select(r => Label(r.OptionKey))),
            QuestionTypes.Matrix => string.Join("; ", rows.Select(r => RowLabel(r.RowKey) + ": " + Label(r.OptionKey))),
            QuestionTypes.Ranking => string.Join(" > ", rows.OrderBy(r => r.Number).Select(r => Label(r.OptionKey))),
            QuestionTypes.Duel => string.Join("; ", rows.Select(r => Label(r.OptionKey) + " > " + Label(r.RowKey))),
            QuestionTypes.Rating => rows[0].Number?.ToString("0", ci) + " / " + q.ScaleMax.ToString(ci),
            _ when rows[0].Number is { } n => n.ToString("0.####", ci),
            _ => rows[0].Text ?? "",
        };
    }

    [GeneratedRegex(@"\{\{q:([a-z0-9_]{1,16})\}\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    public static partial Regex PipeRegex();

    /// <summary>Estimated minutes to complete (rounded up, at least 1).</summary>
    public static int EstimatedMinutes(FormDefinition def)
    {
        var seconds = def.AllQuestions.Sum(q => q.Type switch
        {
            QuestionTypes.ShortText or QuestionTypes.Email or QuestionTypes.Number or QuestionTypes.Date => 15,
            QuestionTypes.LongText => 45,
            QuestionTypes.Matrix => 6 * Math.Max(1, q.Rows.Count),
            QuestionTypes.Ranking => 4 * q.Options.Count,
            QuestionTypes.Duel => 3 * DuelPairs(q).Count,
            QuestionTypes.Statement => 5,
            _ => 8,
        });
        return Math.Max(1, (int)Math.Ceiling(seconds / 60.0));
    }
}
