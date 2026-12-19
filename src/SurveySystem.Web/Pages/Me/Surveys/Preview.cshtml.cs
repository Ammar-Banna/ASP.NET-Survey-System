using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;
using SurveySystem.Web.Pages.Shared;

namespace SurveySystem.Web.Pages.Me.Surveys;

/// <summary>The draft exactly as respondents would see it, with branching and piping live; it cannot be submitted.</summary>
public class PreviewModel(SurveyStore store, IOptions<PlatformOptions> platform) : SurveyPageModel(store)
{
    public FormView View { get; private set; } = null!;
    public List<ValidationIssue> Issues { get; private set; } = [];
    public int Minutes { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        var def = FormDefinition.Parse(Survey.DraftJson);
        Issues = DefinitionValidator.Check(def, platform.Value, forPublish: true);
        Minutes = FormLogic.EstimatedMinutes(def);
        View = new FormView { Definition = def, Culture = Loc.CurrentCulture, Preview = true };
        return Page();
    }
}
