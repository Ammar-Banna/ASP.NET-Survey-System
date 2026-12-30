using System.Globalization;
using System.Runtime.CompilerServices;
using Dapper;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Forms;

/// <summary>One line of the export query: a response with one of its answers (or none).</summary>
internal sealed record ExportRow(long ResponseID, int Version, DateTime SubmittedAt, string Culture, int? Seconds, string? Email, int? Score, int? MaxScore,
                                 string? QuestionKey, string? OptionKey, string? RowKey, decimal? NumberValue, string? TextValue);

/// <summary>Individual responses for the survey's owner: the paged list and the CSV export.</summary>
public sealed class ResponseReader(Db db, SurveyStore store, QuestionHistory history)
{
    public async Task<(List<ResponseView> Items, int Total)> ResponsesAsync(SurveyRecord survey, string culture, int page, int pageSize,
                                                                               CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var total = survey.ResponseCount;
        var rows = (await c.QueryAsync<(long ResponseID, int Version, DateTime SubmittedAt, string? Email, int? Score, int? MaxScore, int? Seconds)>(
            new CommandDefinition("""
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
            items.Add(new ResponseView(r.ResponseID, r.Version, r.SubmittedAt, r.Email, r.Score, r.MaxScore, r.Seconds, list));
        }
        return (items, total);
    }

    /// <summary>All responses as CSV rows (header first), streamed without loading everything into memory.</summary>
    public async IAsyncEnumerable<string[]> CsvRowsAsync(SurveyRecord survey, string culture, [EnumeratorCancellation] CancellationToken ct)
    {
        var (latest, questions) = await history.LoadAsync(survey, ct);
        if (latest is null) yield break;
        var askEmail = latest.Settings.Dedup == DedupModes.Email;
        var quiz = latest.Settings.Quiz;
        var header = new List<string> { "Response", "Submitted (UTC)", "Version", "Language", "Seconds" };
        if (askEmail) header.Add("Email");
        if (quiz) header.Add("Score");
        header.AddRange(questions.Select(q => q.Definition.T(q.Question.Title, culture) + (q.Retired ? " (removed)" : "")));
        yield return header.ToArray();

        await using var c = await db.OpenAsync(ct);
        var rows = c.QueryUnbufferedAsync<ExportRow>("""
            SELECT r.ResponseID, r.Version, r.SubmittedAt, r.Culture, r.DurationSeconds AS Seconds, r.RespondentEmail AS Email, r.Score, r.MaxScore,
                   a.QuestionKey, a.OptionKey, a.RowKey, a.NumberValue, a.TextValue
              FROM dbo.FormResponses r LEFT JOIN dbo.FormAnswers a ON a.ResponseID = r.ResponseID
             WHERE r.SurveyID = @surveyId
             ORDER BY r.ResponseID, a.Seq
            """, new { surveyId = survey.SurveyID }).WithCancellation(ct);

        string[] CsvRow(ExportRow response, Dictionary<string, List<AnswerRow>> answers)
        {
            var cells = new List<string>
            {
                Text(response.ResponseID), response.SubmittedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Text(response.Version), response.Culture, Text(response.Seconds),
            };
            if (askEmail) cells.Add(response.Email ?? "");
            if (quiz) cells.Add(response.MaxScore is > 0 ? $"{response.Score}/{response.MaxScore}" : "");
            cells.AddRange(questions.Select(q => q.Versions.Contains(response.Version)
                ? FormLogic.Display(q.Definition, q.Question, answers.GetValueOrDefault(q.Question.Key), culture)
                : ""));
            return [.. cells];
        }

        // Rows arrive grouped by response: collect the answers of one, and write it out when the next begins.
        ExportRow? current = null;
        var answers = new Dictionary<string, List<AnswerRow>>(StringComparer.Ordinal);
        await foreach (var row in rows)
        {
            if (row.ResponseID != current?.ResponseID)
            {
                if (current is not null) yield return CsvRow(current, answers);
                current = row;
                answers.Clear();
            }
            if (row.QuestionKey is not { } question) continue;
            if (!answers.TryGetValue(question, out var list)) answers[question] = list = [];
            list.Add(new AnswerRow(question, row.OptionKey, row.RowKey, row.NumberValue, row.TextValue));
        }
        if (current is not null) yield return CsvRow(current, answers);
    }

    private static string Text(long? number) => number?.ToString(CultureInfo.InvariantCulture) ?? "";
}
