using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Runtime.CompilerServices;
using Dapper;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

public sealed record OptionStat(string Key, string Label, int Count, double Percent, bool Correct = false);
public sealed record NumberStat(decimal Value, int Count);
public sealed record WordStat(string Word, int Count, int Weight);
public sealed record RankStat(string Key, string Label, double AverageRank, int FirstPlace);
public sealed record DuelStat(string Key, string Label, int Wins, int Appearances, double WinRate);

public sealed class QuestionResult
{
    public required FormQuestion Question { get; init; }
    public required FormDefinition Definition { get; init; }
    public bool Retired { get; init; }
    public int Answered { get; set; }
    public List<OptionStat> Options { get; } = [];
    public List<NumberStat> Distribution { get; } = [];
    public decimal? Average { get; set; }
    public decimal? Median { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
    public (int Detractors, int Passives, int Promoters, int Score)? Nps { get; set; }
    /// <summary>Matrix: row key → column key → count.</summary>
    public Dictionary<string, Dictionary<string, int>> Matrix { get; } = [];
    public List<RankStat> Ranking { get; } = [];
    public List<DuelStat> Duel { get; } = [];
    public List<string> RecentTexts { get; } = [];
    public List<WordStat> Words { get; } = [];
    public int CorrectCount { get; set; }
}

public sealed class SurveyResults
{
    public int Responses { get; set; }
    public int? AverageSeconds { get; set; }
    public double? AverageScorePercent { get; set; }
    public DateTime? LastResponseAt { get; set; }
    public List<(DateOnly Day, int Count)> Daily { get; } = [];
    public List<QuestionResult> Questions { get; } = [];
    public FormDefinition? Latest { get; set; }
}

public sealed record ResponseView(long ResponseID, int Version, DateTime SubmittedAt, string? Email, int? Score, int? MaxScore, int? DurationSeconds,
                                  List<(string Title, string Value)> Answers);

/// <summary>
/// Results for one survey, aggregated in SQL (a handful of grouped queries regardless of question count).
/// An optional filter keeps only responses that picked one option of one question; every chart then reflects that slice.
/// Questions removed in later versions are still reported ("retired"), so publishing never hides old answers.
/// </summary>
public sealed class ResultsService(Db db, SurveyStore store, IMemoryCache cache, IOptions<CachingOptions> caching)
{
    // One computation per key at a time; everyone else asking meanwhile awaits the same task.
    private static readonly ConcurrentDictionary<string, Lazy<Task<SurveyResults>>> InFlight = new(StringComparer.Ordinal);

    private const string Slice = """
        WITH slice AS (
          SELECT r.ResponseID FROM dbo.FormResponses r
           WHERE r.SurveyID = @surveyId
             AND (@fq IS NULL OR EXISTS (SELECT 1 FROM dbo.FormAnswers f WHERE f.ResponseID = r.ResponseID AND f.QuestionKey = @fq AND f.OptionKey = @fo)))
        """;

    /// <summary>Latest version's questions in order, then questions that only exist in older versions.</summary>
    public async Task<(FormDefinition? Latest, List<(FormQuestion Q, FormDefinition Def, bool Retired)> Questions)> QuestionsAsync(SurveyRecord survey, CancellationToken ct)
    {
        if (survey.PublishedVersion is not int latestVersion) return (null, []);
        var latest = await store.GetVersionAsync(survey.SurveyID, latestVersion, ct);
        if (latest is null) return (null, []);
        var list = latest.AllQuestions.Where(q => q.Answerable).Select(q => (q, latest, false)).ToList();
        var seen = list.Select(x => x.q.Key).ToHashSet(StringComparer.Ordinal);
        for (var v = latestVersion - 1; v >= 1; v--)
        {
            var old = await store.GetVersionAsync(survey.SurveyID, v, ct);
            if (old is null) continue;
            foreach (var q in old.AllQuestions.Where(q => q.Answerable && seen.Add(q.Key))) list.Add((q, old, true));
        }
        return (latest, list);
    }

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
        var (latest, questions) = await QuestionsAsync(survey, ct);
        results.Latest = latest;
        if (latest is null) return results;
        if (!DefinitionValidator.IsKey(filterQuestion) || !DefinitionValidator.IsKey(filterOption)) filterQuestion = filterOption = null;
        var args = new { surveyId = survey.SurveyID, fq = filterQuestion, fo = filterOption };

        await using var c = await db.OpenAsync(ct);
        using var grid = await c.QueryMultipleAsync(new CommandDefinition(Slice + """
            SELECT COUNT(*) AS Responses, AVG(CAST(r.DurationSeconds AS FLOAT)) AS AvgSeconds,
                   AVG(CASE WHEN r.MaxScore > 0 THEN 100.0 * r.Score / r.MaxScore END) AS AvgScore, MAX(r.SubmittedAt) AS LastAt
              FROM dbo.FormResponses r JOIN slice ON slice.ResponseID = r.ResponseID;
            """ + Slice + """
            SELECT CAST(r.SubmittedAt AS DATE) AS Day, COUNT(*) AS N
              FROM dbo.FormResponses r JOIN slice ON slice.ResponseID = r.ResponseID
             WHERE r.SubmittedAt >= DATEADD(DAY, -13, CAST(SYSUTCDATETIME() AS DATE))
             GROUP BY CAST(r.SubmittedAt AS DATE);
            """ + Slice + """
            SELECT a.QuestionKey, COUNT(DISTINCT a.ResponseID) AS N
              FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
             WHERE a.SurveyID = @surveyId GROUP BY a.QuestionKey;
            """ + Slice + """
            SELECT a.QuestionKey, a.OptionKey, a.RowKey, COUNT(*) AS N, AVG(a.NumberValue) AS Avg,
                   SUM(CASE WHEN a.NumberValue = 1 THEN 1 ELSE 0 END) AS Firsts
              FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
             WHERE a.SurveyID = @surveyId AND a.OptionKey IS NOT NULL
             GROUP BY a.QuestionKey, a.OptionKey, a.RowKey;
            """ + Slice + """
            SELECT a.QuestionKey, a.NumberValue AS Value, COUNT(*) AS N
              FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
             WHERE a.SurveyID = @surveyId AND a.OptionKey IS NULL AND a.NumberValue IS NOT NULL
             GROUP BY a.QuestionKey, a.NumberValue;
            """ + Slice + """
            SELECT QuestionKey, TextValue FROM (
              SELECT a.QuestionKey, a.TextValue, ROW_NUMBER() OVER (PARTITION BY a.QuestionKey ORDER BY a.ResponseID DESC) AS rn
                FROM dbo.FormAnswers a JOIN slice ON slice.ResponseID = a.ResponseID
               WHERE a.SurveyID = @surveyId AND a.TextValue IS NOT NULL) x
             WHERE rn <= 300;
            """, args, commandTimeout: 15, cancellationToken: ct));

        var head = await grid.ReadSingleAsync<(int Responses, double? AvgSeconds, double? AvgScore, DateTime? LastAt)>();
        results.Responses = head.Responses;
        results.AverageSeconds = head.AvgSeconds is { } s ? (int)Math.Round(s) : null;
        results.AverageScorePercent = head.AvgScore;
        results.LastResponseAt = head.LastAt;
        var daily = (await grid.ReadAsync<(DateTime Day, int N)>()).ToDictionary(x => DateOnly.FromDateTime(x.Day), x => x.N);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        for (var d = today.AddDays(-13); d <= today; d = d.AddDays(1)) results.Daily.Add((d, daily.GetValueOrDefault(d)));
        var answered = (await grid.ReadAsync<(string Q, int N)>()).ToDictionary(x => x.Q, x => x.N, StringComparer.Ordinal);
        var optionRows = (await grid.ReadAsync<(string Q, string O, string? R, int N, decimal? Avg, int Firsts)>()).ToLookup(x => x.Q, StringComparer.Ordinal);
        var numberRows = (await grid.ReadAsync<(string Q, decimal Value, int N)>()).ToLookup(x => x.Q, StringComparer.Ordinal);
        var textRows = (await grid.ReadAsync<(string Q, string Text)>()).ToLookup(x => x.Q, StringComparer.Ordinal);

        foreach (var (q, def, retired) in questions)
        {
            var r = new QuestionResult { Question = q, Definition = def, Retired = retired, Answered = answered.GetValueOrDefault(q.Key) };
            string Label(string key) => def.T(q.Options.FirstOrDefault(o => o.Key == key)?.Label, culture) is { Length: > 0 } l ? l : key;
            var opts = optionRows[q.Key].ToList();
            switch (q.Type)
            {
                case QuestionTypes.Single or QuestionTypes.Dropdown or QuestionTypes.Multi:
                    foreach (var o in q.Options)
                    {
                        var n = opts.Where(x => x.O == o.Key).Sum(x => x.N);
                        r.Options.Add(new OptionStat(o.Key, Label(o.Key), n, r.Answered == 0 ? 0 : 100.0 * n / r.Answered, o.Correct));
                    }
                    break;
                case QuestionTypes.Matrix:
                    foreach (var row in q.Rows)
                        r.Matrix[row.Key] = q.Options.ToDictionary(o => o.Key, o => opts.Where(x => x.R == row.Key && x.O == o.Key).Sum(x => x.N), StringComparer.Ordinal);
                    break;
                case QuestionTypes.Ranking:
                    foreach (var o in q.Options)
                    {
                        var x = opts.FirstOrDefault(y => y.O == o.Key);
                        r.Ranking.Add(new RankStat(o.Key, Label(o.Key), x.N == 0 ? 0 : (double)(x.Avg ?? 0), x.Firsts));
                    }
                    r.Ranking.Sort((a, b) => (a.AverageRank == 0 ? 99 : a.AverageRank).CompareTo(b.AverageRank == 0 ? 99 : b.AverageRank));
                    break;
                case QuestionTypes.Duel:
                    foreach (var o in q.Options)
                    {
                        var wins = opts.Where(x => x.O == o.Key).Sum(x => x.N);
                        var losses = opts.Where(x => x.R == o.Key).Sum(x => x.N);
                        r.Duel.Add(new DuelStat(o.Key, Label(o.Key), wins, wins + losses, wins + losses == 0 ? 0 : 100.0 * wins / (wins + losses)));
                    }
                    r.Duel.Sort((a, b) => b.WinRate.CompareTo(a.WinRate));
                    break;
            }
            if (QuestionTypes.IsNumeric(q.Type))
            {
                var dist = numberRows[q.Key].OrderBy(x => x.Value).Select(x => new NumberStat(x.Value, x.N)).ToList();
                if (q.Type is QuestionTypes.Scale or QuestionTypes.Rating or QuestionTypes.Emoji or QuestionTypes.Nps)
                    for (var v = q.RangeMin; v <= q.ScaleMax; v++)
                        r.Distribution.Add(new NumberStat(v, dist.FirstOrDefault(d => d.Value == v)?.Count ?? 0));
                else r.Distribution.AddRange(dist);
                Stats(r, dist);
                if (q.Type == QuestionTypes.Nps && r.Answered > 0)
                {
                    var det = dist.Where(d => d.Value <= 6).Sum(d => d.Count);
                    var pro = dist.Where(d => d.Value >= 9).Sum(d => d.Count);
                    var total = dist.Sum(d => d.Count);
                    r.Nps = (det, total - det - pro, pro, (int)Math.Round(100.0 * (pro - det) / total));
                }
            }
            if (q.Type is QuestionTypes.ShortText or QuestionTypes.LongText or QuestionTypes.Email or QuestionTypes.Date)
            {
                var texts = textRows[q.Key].Select(x => x.Text).ToList();
                r.RecentTexts.AddRange(texts.Take(8));
                if (q.Type is QuestionTypes.ShortText or QuestionTypes.LongText) r.Words.AddRange(WordCloud(texts));
            }
            if (def.Settings.Quiz && QuestionTypes.CanScore(q.Type) && q.Options.Any(o => o.Correct) && q.Type != QuestionTypes.Multi)
                r.CorrectCount = r.Options.Where(o => o.Correct).Sum(o => o.Count);
            results.Questions.Add(r);
        }
        return results;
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

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the","and","for","are","but","not","you","your","with","this","that","was","were","have","has","had","its","our","out","all","can","too","very","just",
        "they","them","their","from","there","what","when","which","who","will","would","could","should","about","more","less","some","than","then","also","into",
        "really","because","been","being","much","many","only","like","get","got","one","two",
        "في","من","على","الى","الي","عن","مع","هذا","هذه","ذلك","التي","الذي","كان","كانت","لكن","او","ثم","قد","لا","ما","لم","لن","هو","هي","انا","نحن","انت",
        "كل","بعض","جدا","ايضا","عند","حتى","اذا","لقد","هناك","كما","بين","غير","فقط","مثل","يكون","وهو","وهي","وال","ولا","فيه","فيها","به","بها",
    };

    /// <summary>Most frequent words, folded like the admin search (case, Latin accents, harakat, Arabic letter variants).</summary>
    public static List<WordStat> WordCloud(IEnumerable<string> texts, int top = 24)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            var folded = InputRules.SearchKey(text);
            var start = -1;
            for (var i = 0; i <= folded.Length; i++)
            {
                var letter = i < folded.Length && char.IsLetterOrDigit(folded[i]);
                if (letter && start < 0) start = i;
                else if (!letter && start >= 0)
                {
                    var word = folded[start..i];
                    if (word.StartsWith("ال", StringComparison.Ordinal) && word.Length > 4) word = word[2..]; // "the" prefix in Arabic
                    if (word.Length >= 3 && !StopWords.Contains(word) && !word.All(char.IsDigit))
                        counts[word] = counts.GetValueOrDefault(word) + 1;
                    start = -1;
                }
            }
        }
        var list = counts.Where(kv => kv.Value > 1 || counts.Count < 12).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(top).ToList();
        if (list.Count == 0) return [];
        var max = list[0].Value;
        return list.Select(kv => new WordStat(kv.Key, kv.Value, Math.Clamp(1 + (int)Math.Round(4.0 * kv.Value / max), 1, 5))).ToList();
    }

    public async Task<(List<ResponseView> Items, int Total)> ResponsesAsync(SurveyRecord survey, string culture, int page, int pageSize, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var total = survey.ResponseCount;
        var rows = (await c.QueryAsync<(long ResponseID, int Version, DateTime SubmittedAt, string? Email, int? Score, int? MaxScore, int? Duration)>(new CommandDefinition("""
            SELECT ResponseID, Version, SubmittedAt, RespondentEmail, Score, MaxScore, DurationSeconds
              FROM dbo.FormResponses WHERE SurveyID = @surveyId
             ORDER BY ResponseID DESC OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY
            """, new { surveyId = survey.SurveyID, skip = (page - 1) * pageSize, take = pageSize }, cancellationToken: ct))).ToList();
        if (rows.Count == 0) return ([], total);
        var ids = rows.Select(r => r.ResponseID).ToArray();
        var answers = (await c.QueryAsync<(long ResponseID, string Q, string? O, string? R, decimal? N, string? T)>(new CommandDefinition("""
            SELECT ResponseID, QuestionKey, OptionKey, RowKey, NumberValue, TextValue FROM dbo.FormAnswers
             WHERE ResponseID IN @ids ORDER BY ResponseID, Seq
            """, new { ids }, cancellationToken: ct))).ToLookup(a => a.ResponseID);
        var items = new List<ResponseView>();
        foreach (var r in rows)
        {
            var def = await store.GetVersionAsync(survey.SurveyID, r.Version, ct);
            var byQuestion = answers[r.ResponseID].GroupBy(a => a.Q, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(a => new AnswerRow(a.Q, a.O, a.R, a.N, a.T)).ToList(), StringComparer.Ordinal);
            var list = new List<(string, string)>();
            if (def is not null)
                foreach (var q in def.AllQuestions.Where(q => q.Answerable))
                    list.Add((def.T(q.Title, culture), FormLogic.Display(def, q, byQuestion.GetValueOrDefault(q.Key), culture)));
            items.Add(new ResponseView(r.ResponseID, r.Version, r.SubmittedAt, r.Email, r.Score, r.MaxScore, r.Duration, list));
        }
        return (items, total);
    }

    /// <summary>All responses as CSV rows (header first), streamed without loading everything into memory.</summary>
    public async IAsyncEnumerable<string[]> CsvRowsAsync(SurveyRecord survey, string culture, [EnumeratorCancellation] CancellationToken ct)
    {
        var (latest, questions) = await QuestionsAsync(survey, ct);
        if (latest is null) yield break;
        var askEmail = latest.Settings.Dedup == DedupModes.Email;
        var quiz = latest.Settings.Quiz;
        var header = new List<string> { "Response", "Submitted (UTC)", "Version", "Language", "Seconds" };
        if (askEmail) header.Add("Email");
        if (quiz) header.Add("Score");
        header.AddRange(questions.Select(x => x.Def.T(x.Q.Title, culture) + (x.Retired ? " (removed)" : "")));
        yield return header.ToArray();

        await using var c = await db.OpenAsync(ct);
        var reader = c.QueryUnbufferedAsync<(long ResponseID, int Version, DateTime SubmittedAt, string Culture, int? Duration, string? Email, int? Score, int? MaxScore,
                                                   string? Q, string? O, string? R, decimal? N, string? T)>("""
            SELECT r.ResponseID, r.Version, r.SubmittedAt, r.Culture, r.DurationSeconds, r.RespondentEmail, r.Score, r.MaxScore,
                   a.QuestionKey, a.OptionKey, a.RowKey, a.NumberValue, a.TextValue
              FROM dbo.FormResponses r LEFT JOIN dbo.FormAnswers a ON a.ResponseID = r.ResponseID
             WHERE r.SurveyID = @surveyId
             ORDER BY r.ResponseID, a.Seq
            """, new { surveyId = survey.SurveyID }).WithCancellation(ct);

        long current = -1;
        (long Id, int Version, DateTime At, string Culture, int? Duration, string? Email, int? Score, int? Max) meta = default;
        var answers = new Dictionary<string, List<AnswerRow>>(StringComparer.Ordinal);
        string[] Build()
        {
            var row = new List<string>
            {
                meta.Id.ToString(CultureInfo.InvariantCulture), meta.At.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                meta.Version.ToString(CultureInfo.InvariantCulture), meta.Culture ?? "", meta.Duration?.ToString(CultureInfo.InvariantCulture) ?? "",
            };
            if (askEmail) row.Add(meta.Email ?? "");
            if (quiz) row.Add(meta.Max is > 0 ? $"{meta.Score}/{meta.Max}" : "");
            foreach (var (q, def, _) in questions) row.Add(FormLogic.Display(def, q, answers.GetValueOrDefault(q.Key), culture));
            return row.ToArray();
        }
        await foreach (var x in reader)
        {
            if (x.ResponseID != current)
            {
                if (current >= 0) yield return Build();
                current = x.ResponseID;
                meta = (x.ResponseID, x.Version, x.SubmittedAt, x.Culture, x.Duration, x.Email, x.Score, x.MaxScore);
                answers.Clear();
            }
            if (x.Q is not null)
            {
                if (!answers.TryGetValue(x.Q, out var list)) answers[x.Q] = list = [];
                list.Add(new AnswerRow(x.Q, x.O, x.R, x.N, x.T));
            }
        }
        if (current >= 0) yield return Build();
    }
}
