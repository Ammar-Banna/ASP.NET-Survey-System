using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Web.Pages.Me.Surveys;

/// <summary>Base for the per-survey owner pages: loads the survey scoped to the signed-in owner, or 404.</summary>
public abstract class SurveyPageModel(SurveyStore store) : PageModel
{
    protected SurveyStore Store { get; } = store;
    public SurveyRecord Survey { get; private set; } = null!;
    protected int OwnerId => MemberSignIn.Id(User);

    protected async Task<bool> LoadAsync(int id, CancellationToken ct)
    {
        var survey = await Store.GetAsync(OwnerId, id, ct);
        if (survey is null) return false;
        Survey = survey;
        return true;
    }
}
