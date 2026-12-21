using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Primitives;
using SurveySystem.Web.Features.Survey;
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
            var (rows, error) = ParseQuestion(q, form, limits);
            if (rows.Count > 0) raw[q.Key] = rows;
            if (error is not null) formatErrors[q.Key] = error;
        }

        var visited = Path(def, raw);
        var answers = new Dictionary<string, List<AnswerRow>>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in def.Sections.Where(s => visited.Contains(s.Key)))
        {
            foreach (var q in section.Questions.Where(q => q.Answerable))
            {
                if (formatErrors.TryGetValue(q.Key, out var fe)) { errors[q.Key] = fe; continue; }
                if (raw.TryGetValue(q.Key, out var rows)) answers[q.Key] = rows;
                else if (q.Required) errors[q.Key] = q.Type is QuestionTypes.Matrix or QuestionTypes.Duel or QuestionTypes.Ranking ? "Respond.Error.CompleteAll" : "Respond.Error.Required";
                if (q.Required && answers.TryGetValue(q.Key, out var r2) && !Complete(q, r2))
                {
                    errors[q.Key] = "Respond.Error.CompleteAll";
                    answers.Remove(q.Key);
                }
            }
        }
        int? score = null, max = null;
        if (def.Settings.Quiz) { var (s, m) = Score(def, answers, visited); if (m > 0) (score, max) = (s, m); }
        return new ParsedResponse(answers, errors, visited, score, max);
    }

    private static bool Complete(FormQuestion q, List<AnswerRow> rows) => q.Type switch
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
        var guard = 0;
        while (index < def.Sections.Count && guard++ <= def.Sections.Count)
        {
            var section = def.Sections[index];
            path.Add(section.Key);
            string? target = null;
            foreach (var q in section.Questions.Where(q => QuestionTypes.CanBranch(q.Type)))
            {
                if (answers.TryGetValue(q.Key, out var rows) && rows.Count > 0 &&
                    q.Options.FirstOrDefault(o => o.Key == rows[0].OptionKey)?.Goto is { } g)
                {
                    target = g;
                    break;
                }
            }
            target ??= section.Next;
            if (target == "end") break;
            var next = target is null ? index + 1 : def.Sections.FindIndex(s => s.Key == target);
            if (next <= index) next = index + 1; // validator forbids backward jumps; stay safe anyway
            index = next;
        }
        return path;
    }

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

    private static (List<AnswerRow> Rows, string? Error) ParseQuestion(FormQuestion q, IFormCollection form, PlatformOptions limits)
    {
        var rows = new List<AnswerRow>();
        string? One() => form.TryGetValue(Field(q.Key), out var v) && !StringValues.IsNullOrEmpty(v) ? v.ToString().Trim() : null;
        switch (q.Type)
        {
            case QuestionTypes.ShortText:
            case QuestionTypes.LongText:
            {
                var max = q.Type == QuestionTypes.ShortText ? MaxShortText : limits.MaxTextAnswer;
                var text = CleanText(One(), allowNewLines: q.Type == QuestionTypes.LongText);
                if (text is null) break;
                if (text.Length > max) return (rows, "Respond.Error.TooLong");
                rows.Add(new AnswerRow(q.Key, Text: text));
                break;
            }
            case QuestionTypes.Email:
            {
                var value = One();
                if (value is null) break;
                var email = InputRules.NormalizeEmail(value);
                if (email is null) return (rows, "Error.Email.Invalid");
                rows.Add(new AnswerRow(q.Key, Text: email));
                break;
            }
            case QuestionTypes.Number:
            {
                var value = One();
                if (value is null) break;
                if (!TryNumber(value, out var n) || (q.Min is { } mn && n < mn) || (q.Max is { } mx && n > mx)) return (rows, "Respond.Error.Number");
                rows.Add(new AnswerRow(q.Key, Number: n));
                break;
            }
            case QuestionTypes.Date:
            {
                var value = One();
                if (value is null) break;
                if (!DateOnly.TryParseExact(DigitsToAscii(value), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || d.Year is < 1900 or > 2200)
                    return (rows, "Respond.Error.Date");
                rows.Add(new AnswerRow(q.Key, Text: d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                break;
            }
            case QuestionTypes.Single:
            case QuestionTypes.Dropdown:
            {
                var value = One();
                if (value is null) break;
                if (q.Options.All(o => o.Key != value)) return (rows, "Respond.Error.Choice");
                rows.Add(new AnswerRow(q.Key, OptionKey: value));
                break;
            }
            case QuestionTypes.Multi:
            {
                var values = form.TryGetValue(Field(q.Key), out var v) ? v.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Distinct(StringComparer.Ordinal).ToList() : [];
                if (values.Count == 0) break;
                if (values.Any(x => q.Options.All(o => o.Key != x))) return (rows, "Respond.Error.Choice");
                if ((q.MinPicks is { } min && values.Count < min) || (q.MaxPicks is { } max && values.Count > max)) return (rows, "Respond.Error.Picks");
                // Store in the survey's option order so results and CSV read naturally.
                rows.AddRange(q.Options.Where(o => values.Contains(o.Key)).Select(o => new AnswerRow(q.Key, OptionKey: o.Key)));
                break;
            }
            case QuestionTypes.Scale:
            case QuestionTypes.Rating:
            case QuestionTypes.Emoji:
            case QuestionTypes.Nps:
            {
                var value = One();
                if (value is null) break;
                if (!int.TryParse(DigitsToAscii(value), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < q.RangeMin || n > q.ScaleMax)
                    return (rows, "Respond.Error.Choice");
                rows.Add(new AnswerRow(q.Key, Number: n));
                break;
            }
            case QuestionTypes.Slider:
            {
                var value = One();
                if (value is null) break;
                if (!TryNumber(value, out var n) || n < q.SliderMin || n > q.SliderMax || (n - q.SliderMin) % q.SliderStep != 0)
                    return (rows, "Respond.Error.Number");
                rows.Add(new AnswerRow(q.Key, Number: n));
                break;
            }
            case QuestionTypes.Matrix:
            {
                foreach (var r in q.Rows)
                {
                    if (!form.TryGetValue(Field(q.Key, r.Key), out var v) || StringValues.IsNullOrEmpty(v)) continue;
                    var value = v.ToString();
                    if (q.Options.All(o => o.Key != value)) return (rows, "Respond.Error.Choice");
                    rows.Add(new AnswerRow(q.Key, OptionKey: value, RowKey: r.Key));
                }
                break;
            }
            case QuestionTypes.Ranking:
            {
                var ranks = new List<(FormOption Option, int Rank)>();
                foreach (var o in q.Options)
                {
                    if (!form.TryGetValue(Field(q.Key, o.Key), out var v) || StringValues.IsNullOrEmpty(v)) continue;
                    if (!int.TryParse(DigitsToAscii(v.ToString()), NumberStyles.None, CultureInfo.InvariantCulture, out var rank)) return (rows, "Respond.Error.Ranking");
                    ranks.Add((o, rank));
                }
                if (ranks.Count == 0) break;
                // A full ranking is a permutation of 1..n; anything else (ties, gaps, partial) is ambiguous.
                if (ranks.Count != q.Options.Count || !ranks.Select(r => r.Rank).Order().SequenceEqual(Enumerable.Range(1, q.Options.Count)))
                    return (rows, "Respond.Error.Ranking");
                rows.AddRange(ranks.OrderBy(r => r.Rank).Select(r => new AnswerRow(q.Key, OptionKey: r.Option.Key, Number: r.Rank)));
                break;
            }
            case QuestionTypes.Duel:
            {
                var pairs = DuelPairs(q);
                for (var i = 0; i < pairs.Count; i++)
                {
                    if (!form.TryGetValue(Field(q.Key, i.ToString(CultureInfo.InvariantCulture)), out var v) || StringValues.IsNullOrEmpty(v)) continue;
                    var winner = v.ToString();
                    var (a, b) = pairs[i];
                    if (winner != a.Key && winner != b.Key) return (rows, "Respond.Error.Choice");
                    rows.Add(new AnswerRow(q.Key, OptionKey: winner, RowKey: winner == a.Key ? b.Key : a.Key, Number: i));
                }
                break;
            }
        }
        return (rows, null);
    }

    /// <summary>Removes control and invisible formatting characters (keeps ZWNJ/ZWJ for Arabic), trims, NFC.</summary>
    public static string? CleanText(string? raw, bool allowNewLines)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Normalize(NormalizationForm.FormC))
        {
            if (ch == '\r') continue;
            if (ch == '\n') { sb.Append(allowNewLines ? '\n' : ' '); continue; }
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (cat is UnicodeCategory.Format && ch is not ('\u200C' or '\u200D')) continue; // bidi overrides etc.
            sb.Append(ch);
        }
        var text = sb.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Removes the characters <see cref="CleanText"/> removes, without trimming or touching new lines,
    /// so text being edited in the builder keeps its shape.
    /// </summary>
    public static string? StripInvisible(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return raw;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Normalize(NormalizationForm.FormC))
        {
            if (ch is '\n' or '\t') { sb.Append(ch); continue; }
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (cat is UnicodeCategory.Format && ch is not ('\u200C' or '\u200D')) continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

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
