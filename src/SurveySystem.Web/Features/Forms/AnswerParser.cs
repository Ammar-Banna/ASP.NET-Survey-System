using System.Globalization;
using Microsoft.Extensions.Primitives;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

/// <summary>
/// Reads the posted value of one question: one method per kind of question. The result is the rows to store (none when
/// the question was left empty) or the key of the error to show. Nothing here knows about "required" or branching.
/// </summary>
public static class AnswerParser
{
    public readonly record struct Parsed(IReadOnlyList<AnswerRow> Rows, string? Error)
    {
        public static implicit operator Parsed(AnswerRow row) => new([row], null);
    }

    private static readonly Parsed Empty = new([], null);

    private static Parsed Refused(string error) => new([], error);

    public static Parsed Parse(FormQuestion q, IFormCollection form, PlatformOptions limits)
    {
        // Questions made of several fields read them one by one.
        switch (q.Type)
        {
            case QuestionTypes.Multi: return Picks(q, form);
            case QuestionTypes.Matrix: return Matrix(q, form);
            case QuestionTypes.Ranking: return Ranking(q, form);
            case QuestionTypes.Duel: return Duel(q, form);
        }
        if (Value(form, FormLogic.Field(q.Key))?.Trim() is not { } value) return Empty;
        return q.Type switch
        {
            QuestionTypes.ShortText => Text(q, value, FormLogic.MaxShortText, allowNewLines: false),
            QuestionTypes.LongText => Text(q, value, limits.MaxTextAnswer, allowNewLines: true),
            QuestionTypes.Email => Email(q, value),
            QuestionTypes.Number => Number(q, value),
            QuestionTypes.Slider => Slider(q, value),
            QuestionTypes.Date => Date(q, value),
            QuestionTypes.Single or QuestionTypes.Dropdown => HasOption(q, value) ? new AnswerRow(q.Key, OptionKey: value) : Refused("Respond.Error.Choice"),
            QuestionTypes.Scale or QuestionTypes.Rating or QuestionTypes.Emoji or QuestionTypes.Nps => Step(q, value),
            _ => Empty,
        };
    }

    private static string? Value(IFormCollection form, string field) =>
        form.TryGetValue(field, out var v) && !StringValues.IsNullOrEmpty(v) ? v.ToString() : null;

    private static bool HasOption(FormQuestion q, string key) => q.Options.Any(o => o.Key == key);

    private static bool TryWhole(string value, out int n) =>
        int.TryParse(FormLogic.DigitsToAscii(value), NumberStyles.None, CultureInfo.InvariantCulture, out n);

    private static Parsed Text(FormQuestion q, string value, int max, bool allowNewLines)
    {
        var text = FormLogic.CleanText(value, allowNewLines);
        if (text is null) return Empty;
        return text.Length > max ? Refused("Respond.Error.TooLong") : new AnswerRow(q.Key, Text: text);
    }

    private static Parsed Email(FormQuestion q, string value) =>
        InputRules.NormalizeEmail(value) is { } email ? new AnswerRow(q.Key, Text: email) : Refused("Error.Email.Invalid");

    private static Parsed Number(FormQuestion q, string value)
    {
        var ok = FormLogic.TryNumber(value, out var n) && !(n < q.Min) && !(n > q.Max); // no limit set: the comparison is false
        return ok ? new AnswerRow(q.Key, Number: n) : Refused("Respond.Error.Number");
    }

    private static Parsed Slider(FormQuestion q, string value)
    {
        var ok = FormLogic.TryNumber(value, out var n) && n >= q.SliderMin && n <= q.SliderMax && (n - q.SliderMin) % q.SliderStep == 0;
        return ok ? new AnswerRow(q.Key, Number: n) : Refused("Respond.Error.Number");
    }

    private static Parsed Step(FormQuestion q, string value)
    {
        var ok = TryWhole(value, out var n) && n >= q.RangeMin && n <= q.ScaleMax;
        return ok ? new AnswerRow(q.Key, Number: n) : Refused("Respond.Error.Choice");
    }

    private static Parsed Date(FormQuestion q, string value)
    {
        const string format = "yyyy-MM-dd";
        var ok = DateOnly.TryParseExact(FormLogic.DigitsToAscii(value), format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) &&
                 d.Year is >= 1900 and <= 2200;
        return ok ? new AnswerRow(q.Key, Text: d.ToString(format, CultureInfo.InvariantCulture)) : Refused("Respond.Error.Date");
    }

    private static Parsed Picks(FormQuestion q, IFormCollection form)
    {
        var picked = form[FormLogic.Field(q.Key)].Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToHashSet(StringComparer.Ordinal);
        if (picked.Count == 0) return Empty;
        if (!picked.All(v => HasOption(q, v))) return Refused("Respond.Error.Choice");
        if (picked.Count < q.MinPicks || picked.Count > q.MaxPicks) return Refused("Respond.Error.Picks");
        // Stored in the survey's option order, so results and CSV read naturally.
        return new Parsed([.. q.Options.Where(o => picked.Contains(o.Key)).Select(o => new AnswerRow(q.Key, OptionKey: o.Key))], null);
    }

    private static Parsed Matrix(FormQuestion q, IFormCollection form)
    {
        var rows = new List<AnswerRow>();
        foreach (var row in q.Rows)
        {
            if (Value(form, FormLogic.Field(q.Key, row.Key)) is not { } choice) continue;
            if (!HasOption(q, choice)) return Refused("Respond.Error.Choice");
            rows.Add(new AnswerRow(q.Key, OptionKey: choice, RowKey: row.Key));
        }
        return new Parsed(rows, null);
    }

    /// <summary>A full ranking is a permutation of 1..n; anything else (ties, gaps, partial) is ambiguous.</summary>
    private static Parsed Ranking(FormQuestion q, IFormCollection form)
    {
        var ranks = new List<(string Option, int Rank)>();
        foreach (var option in q.Options)
        {
            if (Value(form, FormLogic.Field(q.Key, option.Key)) is not { } value) continue;
            if (!TryWhole(value, out var rank)) return Refused("Respond.Error.Ranking");
            ranks.Add((option.Key, rank));
        }
        if (ranks.Count == 0) return Empty;
        ranks.Sort((a, b) => a.Rank.CompareTo(b.Rank));
        if (!ranks.Select(r => r.Rank).SequenceEqual(Enumerable.Range(1, q.Options.Count))) return Refused("Respond.Error.Ranking");
        return new Parsed([.. ranks.Select(r => new AnswerRow(q.Key, OptionKey: r.Option, Number: r.Rank))], null);
    }

    private static Parsed Duel(FormQuestion q, IFormCollection form)
    {
        var rows = new List<AnswerRow>();
        var pairs = FormLogic.DuelPairs(q);
        for (var i = 0; i < pairs.Count; i++)
        {
            if (Value(form, FormLogic.Field(q.Key, i.ToString(CultureInfo.InvariantCulture))) is not { } winner) continue;
            var (a, b) = pairs[i];
            if (winner != a.Key && winner != b.Key) return Refused("Respond.Error.Choice");
            rows.Add(new AnswerRow(q.Key, OptionKey: winner, RowKey: winner == a.Key ? b.Key : a.Key, Number: i));
        }
        return new Parsed(rows, null);
    }
}
