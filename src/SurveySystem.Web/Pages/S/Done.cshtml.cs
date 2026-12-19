using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.S;

/// <summary>Thank-you page. The response id travels in a short-lived encrypted token, so nobody can read someone else's quiz review by guessing ids.</summary>
public class DoneModel(SurveyStore store, Db db, IDataProtectionProvider dp) : PageModel
{
    public sealed record ReviewItem(FormQuestion Question, bool Correct, string Yours, string Right);

    public string PublicId { get; private set; } = "";
    public string Culture => Loc.CurrentCulture;
    public FormDefinition? Definition { get; private set; }
    public int? Score { get; private set; }
    public int? MaxScore { get; private set; }
    public bool PublicResults { get; private set; }
    public List<ReviewItem> Review { get; } = [];

    public async Task OnGetAsync(string id, string? r, CancellationToken ct)
    {
        PublicId = id;
        var survey = await store.GetByPublicIdAsync(id, ct);
        if (survey is null || string.IsNullOrEmpty(r)) return;
        PublicResults = survey.PublicResults;
        long responseId;
        try
        {
            var parts = AnswerModel.DoneProtector(dp).Unprotect(r).Split('|');
            if (int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) != survey.SurveyID) return;
            responseId = long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
        }
        catch
        {
            return; // expired or tampered: show the plain thank-you
        }
        await using var c = await db.OpenAsync(ct);
        var head = await c.QuerySingleOrDefaultAsync<(int Version, int? Score, int? MaxScore)>(
            "SELECT Version, Score, MaxScore FROM dbo.FormResponses WHERE ResponseID = @responseId AND SurveyID = @sid", new { responseId, sid = survey.SurveyID });
        if (head == default) return;
        Definition = await store.GetVersionAsync(survey.SurveyID, head.Version, ct);
        Score = head.Score;
        MaxScore = head.MaxScore;
        if (Definition is null || !Definition.Settings.Quiz) return;

        var answers = (await c.QueryAsync<(string Q, string? O, string? R, decimal? N, string? T)>(
            "SELECT QuestionKey, OptionKey, RowKey, NumberValue, TextValue FROM dbo.FormAnswers WHERE ResponseID = @responseId ORDER BY Seq", new { responseId }))
            .GroupBy(a => a.Q).ToDictionary(g => g.Key, g => g.Select(a => new AnswerRow(a.Q, a.O, a.R, a.N, a.T)).ToList());
        foreach (var q in Definition.AllQuestions.Where(q => QuestionTypes.CanScore(q.Type) && q.Options.Any(o => o.Correct)))
        {
            var mine = answers.GetValueOrDefault(q.Key);
            var right = string.Join("; ", q.Options.Where(o => o.Correct).Select(o => Definition.T(o.Label, Culture)));
            Review.Add(new ReviewItem(q, FormLogic.IsCorrect(q, mine), FormLogic.Display(Definition, q, mine, Culture), right));
        }
    }
}
