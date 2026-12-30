using System.Collections.Concurrent;
using Dapper;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

/// <summary>
/// Results for one survey, aggregated in SQL (a handful of grouped queries regardless of question count).
/// An optional filter keeps only responses that picked one option of one question; every chart then reflects that slice.
/// Questions and options removed in later versions are still reported, so publishing never hides old answers.
/// </summary>
public sealed class ResultsService(Db db, QuestionHistory history, IMemoryCache cache, IOptions<CachingOptions> caching)
{
    // One computation per key at a time; everyone else asking meanwhile awaits the same task.
    private static readonly ConcurrentDictionary<string, Lazy<Task<SurveyResults>>> InFlight = new(StringComparer.Ordinal);

    private const string Slice = """
        WITH slice AS (
          SELECT r.ResponseID, r.Version FROM dbo.FormResponses r
           WHERE r.SurveyID = @surveyId
             AND (@fq IS NULL OR EXISTS (SELECT 1 FROM dbo.FormAnswers f WHERE f.ResponseID = r.ResponseID AND f.QuestionKey = @fq AND f.OptionKey = @fo)))

        """;

    /// <summary>One round trip, one result set per row type below. A CTE lives for one statement only, hence the repetition.</summary>
    private const string AggregateSql = Slice + """
        SELECT COUNT(*) AS Responses, AVG(CAST(r.DurationSeconds AS FLOAT)) AS AvgSeconds,
               AVG(CASE WHEN r.MaxScore > 0 THEN 100.0 * r.Score / r.MaxScore END) AS AvgScore, MAX(r.SubmittedAt) AS LastAt
          FROM dbo.FormResponses r JOIN slice ON slice.ResponseID = r.ResponseID;

        """ + Slice + """
        SELECT CAST(r.SubmittedAt AS DATE) AS Day, COUNT(*) AS N
          FROM dbo.FormResponses r JOIN slice ON slice.ResponseID = r.ResponseID
         WHERE r.SubmittedAt >= DATEADD(DAY, -13, CAST(SYSUTCDATETIME() AS DATE))
         GROUP BY CAST(r.SubmittedAt AS DATE);

        """ + Slice + """
        SELECT a.QuestionKey AS Question, slice.Version, COUNT(DISTINCT a.ResponseID) AS N
          FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
         WHERE a.SurveyID = @surveyId GROUP BY a.QuestionKey, slice.Version;

        """ + Slice + """
        SELECT a.QuestionKey AS Question, slice.Version, a.OptionKey AS [Option], a.RowKey AS Row, COUNT(*) AS N, SUM(a.NumberValue) AS Total,
               SUM(CASE WHEN a.NumberValue = 1 THEN 1 ELSE 0 END) AS Firsts
          FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
         WHERE a.SurveyID = @surveyId AND a.OptionKey IS NOT NULL
         GROUP BY a.QuestionKey, slice.Version, a.OptionKey, a.RowKey;

        """ + Slice + """
        SELECT a.QuestionKey AS Question, slice.Version, a.NumberValue AS Value, COUNT(*) AS N
          FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
         WHERE a.SurveyID = @surveyId AND a.OptionKey IS NULL AND a.NumberValue IS NOT NULL
         GROUP BY a.QuestionKey, slice.Version, a.NumberValue;

        """ + Slice + """
        SELECT Question, Version, TextValue AS Text FROM (
          SELECT a.QuestionKey AS Question, slice.Version, a.TextValue, ROW_NUMBER() OVER (PARTITION BY a.QuestionKey ORDER BY a.ResponseID DESC) AS rn
            FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
           WHERE a.SurveyID = @surveyId AND a.TextValue IS NOT NULL) x
         WHERE rn <= 300 ORDER BY Question, rn;
        """;

    private sealed record AnsweredRow(string Question, int Version, int N);
    private sealed record OptionRow(string Question, int Version, string Option, string? Row, int N, decimal? Total, int Firsts);
    private sealed record NumberRow(string Question, int Version, decimal Value, int N);
    private sealed record TextRow(string Question, int Version, string Text);

    /// <summary>
    /// Results, cached for Caching:ResultsTtlSeconds per survey version, culture and filter. A public live wall shown
    /// on many screens, or an owner refreshing during a viral spike, then costs one aggregation per few seconds instead
    /// of one per request. Callers must treat the returned object as read-only: it is shared.
    /// </summary>
    public async Task<SurveyResults> GetAsync(SurveyRecord survey, string culture, string? filterQuestion, string? filterOption, CancellationToken ct)
    {
        var o = caching.Value;
        if (!o.Enabled || o.ResultsTtlSeconds <= 0) return await ComputeAsync(survey, culture, filterQuestion, filterOption, ct);
        var key = $"results:{survey.SurveyID}:{survey.PublishedVersion}:{culture}:{filterQuestion}:{filterOption}";
        if (cache.TryGetValue(key, out SurveyResults? hit) && hit is not null) return hit;
        var lazy = InFlight.GetOrAdd(key, k => new Lazy<Task<SurveyResults>>(async () =>
        {
            try
            {
                // Not tied to the first caller's request: others may be waiting on it.
                var fresh = await ComputeAsync(survey, culture, filterQuestion, filterOption, CancellationToken.None);
                cache.Set(k, fresh, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(o.ResultsTtlSeconds), Size = 1 });
                return fresh;
            }
            finally
            {
                InFlight.TryRemove(k, out _);
            }
        }));
        return await lazy.Value.WaitAsync(ct);
    }

    private async Task<SurveyResults> ComputeAsync(SurveyRecord survey, string culture, string? filterQuestion, string? filterOption, CancellationToken ct)
    {
        var results = new SurveyResults();
        var (latest, questions) = await history.LoadAsync(survey, ct);
        results.Latest = latest;
        if (latest is null) return results;
        if (!DefinitionValidator.IsKey(filterQuestion) || !DefinitionValidator.IsKey(filterOption)) filterQuestion = filterOption = null;

        await using var c = await db.OpenAsync(ct);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition(AggregateSql,
            new { surveyId = survey.SurveyID, fq = filterQuestion, fo = filterOption }, commandTimeout: 15, cancellationToken: ct));

        var head = await grid.ReadSingleAsync<(int Responses, double? AvgSeconds, double? AvgScore, DateTime? LastAt)>();
        results.Responses = head.Responses;
        results.AverageSeconds = head.AvgSeconds is { } s ? (int)Math.Round(s) : null;
        results.AverageScorePercent = head.AvgScore;
        results.LastResponseAt = head.LastAt;
        var daily = (await grid.ReadAsync<(DateTime Day, int N)>()).ToDictionary(x => DateOnly.FromDateTime(x.Day), x => x.N);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        for (var d = today.AddDays(-13); d <= today; d = d.AddDays(1)) results.Daily.Add((d, daily.GetValueOrDefault(d)));

        var answered = (await grid.ReadAsync<AnsweredRow>()).ToLookup(x => x.Question, StringComparer.Ordinal);
        var options = (await grid.ReadAsync<OptionRow>()).ToLookup(x => x.Question, StringComparer.Ordinal);
        var numbers = (await grid.ReadAsync<NumberRow>()).ToLookup(x => x.Question, StringComparer.Ordinal);
        var texts = (await grid.ReadAsync<TextRow>()).ToLookup(x => x.Question, StringComparer.Ordinal);

        foreach (var question in questions)
        {
            var key = question.Question.Key;
            // A key keeps its answers across versions, but only versions that asked the same kind of question can be added up.
            results.Questions.Add(Summarise(question, culture,
                answered[key].Where(x => question.Versions.Contains(x.Version)).Sum(x => x.N),
                options[key].Where(x => question.Versions.Contains(x.Version)).ToList(),
                numbers[key].Where(x => question.Versions.Contains(x.Version)).ToList(),
                texts[key].Where(x => question.Versions.Contains(x.Version)).Select(x => x.Text).ToList()));
        }
        return results;
    }

    private static QuestionResult Summarise(AskedQuestion asked, string culture, int answered, List<OptionRow> picks, List<NumberRow> numbers, List<string> texts)
    {
        // Removed options stay only while somebody's answer points at them.
        var used = picks.SelectMany(x => new[] { x.Option, x.Row }).ToHashSet(StringComparer.Ordinal);
        var q = asked.Question.With(
            asked.Question.Options.Where(o => !asked.Removed.Contains(o.Key) || used.Contains(o.Key)).ToList(),
            asked.Question.Rows.Where(r => !asked.Removed.Contains(r.Key) || used.Contains(r.Key)).ToList());
        var result = new QuestionResult { Question = q, Definition = asked.Definition, Retired = asked.Retired, DomId = asked.DomId, Answered = answered };

        switch (q.Type)
        {
            case QuestionTypes.Single or QuestionTypes.Dropdown or QuestionTypes.Multi:
                AddOptions(result, asked, picks, culture);
                break;
            case QuestionTypes.Matrix:
                foreach (var row in q.Rows)
                    result.Matrix[row.Key] = q.Options.ToDictionary(
                        o => o.Key, o => picks.Where(x => x.Row == row.Key && x.Option == o.Key).Sum(x => x.N), StringComparer.Ordinal);
                break;
            case QuestionTypes.Ranking:
                AddRanking(result, picks, culture);
                break;
            case QuestionTypes.Duel:
                AddDuel(result, picks, culture);
                break;
            case QuestionTypes.ShortText or QuestionTypes.LongText:
                result.RecentTexts.AddRange(texts.Take(8));
                result.Words.AddRange(WordCloud.Of(texts));
                break;
            case QuestionTypes.Email or QuestionTypes.Date:
                result.RecentTexts.AddRange(texts.Take(8));
                break;
            default:
                AddNumbers(result, numbers);
                break;
        }
        return result;
    }

    private static string Label(QuestionResult r, FormOption option, string culture) =>
        r.Definition.T(option.Label, culture) is { Length: > 0 } label ? label : option.Key;

    private static void AddOptions(QuestionResult r, AskedQuestion asked, List<OptionRow> picks, string culture)
    {
        foreach (var o in r.Question.Options)
        {
            var n = picks.Where(x => x.Option == o.Key).Sum(x => x.N);
            r.Options.Add(new OptionStat(o.Key, Label(r, o, culture), n, r.Answered == 0 ? 0 : 100.0 * n / r.Answered, o.Correct, asked.Removed.Contains(o.Key)));
        }
        if (r.Definition.Settings.Quiz && r.Question.Type != QuestionTypes.Multi) r.CorrectCount = r.Options.Where(o => o.Correct).Sum(o => o.Count);
    }

    private static void AddRanking(QuestionResult r, List<OptionRow> picks, string culture)
    {
        foreach (var o in r.Question.Options)
        {
            var rows = picks.Where(x => x.Option == o.Key).ToList();
            var n = rows.Sum(x => x.N);
            r.Ranking.Add(new RankStat(o.Key, Label(r, o, culture), n == 0 ? 0 : (double)(rows.Sum(x => x.Total ?? 0) / n), rows.Sum(x => x.Firsts)));
        }
        r.Ranking.Sort((a, b) => (a.AverageRank == 0 ? 99 : a.AverageRank).CompareTo(b.AverageRank == 0 ? 99 : b.AverageRank));
    }

    private static void AddDuel(QuestionResult r, List<OptionRow> picks, string culture)
    {
        foreach (var o in r.Question.Options)
        {
            var wins = picks.Where(x => x.Option == o.Key).Sum(x => x.N);
            var losses = picks.Where(x => x.Row == o.Key).Sum(x => x.N);
            r.Duel.Add(new DuelStat(o.Key, Label(r, o, culture), wins, wins + losses, wins + losses == 0 ? 0 : 100.0 * wins / (wins + losses)));
        }
        r.Duel.Sort((a, b) => b.WinRate.CompareTo(a.WinRate));
    }

    private static void AddNumbers(QuestionResult r, List<NumberRow> numbers)
    {
        var q = r.Question;
        var dist = numbers.GroupBy(x => x.Value).OrderBy(g => g.Key).Select(g => new NumberStat(g.Key, g.Sum(x => x.N))).ToList();
        if (q.Type is QuestionTypes.Number or QuestionTypes.Slider) r.Distribution.AddRange(dist);
        else
        {
            // An earlier version may have had a wider range: its answers still get a column.
            var from = dist.Count == 0 ? q.RangeMin : Math.Min(q.RangeMin, (int)dist[0].Value);
            var to = dist.Count == 0 ? q.ScaleMax : Math.Max(q.ScaleMax, (int)dist[^1].Value);
            for (var v = from; v <= to; v++) r.Distribution.Add(new NumberStat(v, dist.FirstOrDefault(d => d.Value == v)?.Count ?? 0));
        }
        Stats(r, dist);
        if (q.Type == QuestionTypes.Nps && dist.Count > 0)
        {
            var detractors = dist.Where(d => d.Value <= 6).Sum(d => d.Count);
            var promoters = dist.Where(d => d.Value >= 9).Sum(d => d.Count);
            var total = dist.Sum(d => d.Count);
            r.Nps = (detractors, total - detractors - promoters, promoters, (int)Math.Round(100.0 * (promoters - detractors) / total));
        }
    }

    private static void Stats(QuestionResult r, List<NumberStat> dist)
    {
        var total = dist.Sum(d => d.Count);
        if (total == 0) return;
        r.Min = dist[0].Value;
        r.Max = dist[^1].Value;
        r.Average = Math.Round(dist.Sum(d => d.Value * d.Count) / total, 2);
        // Median from the grouped distribution: no need to fetch every value.
        decimal ValueAt(int index)
        {
            var seen = 0;
            foreach (var d in dist) { seen += d.Count; if (index < seen) return d.Value; }
            return dist[^1].Value;
        }
        r.Median = total % 2 == 1 ? ValueAt(total / 2) : (ValueAt(total / 2 - 1) + ValueAt(total / 2)) / 2;
    }
}
