using Microsoft.AspNetCore.Mvc;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Me.Surveys;

public class ResultsModel(SurveyStore store, ResultsService results) : SurveyPageModel(store)
{
    public SurveyResults Results { get; private set; } = new();
    public string Culture => Loc.CurrentCulture;
    public string? FilterLabel { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, string? fq, string? fo, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        Results = await results.GetAsync(Survey, Culture, fq, fo, ct);
        if (fq is not null && Results.Questions.FirstOrDefault(q => q.Question.Key == fq) is { } fqr &&
            fqr.Question.Options.FirstOrDefault(o => o.Key == fo) is { } option)
            FilterLabel = fqr.Definition.T(fqr.Question.Title, Culture) + " = " + fqr.Definition.T(option.Label, Culture);
        return Page();
    }
}
