using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Pages.S;

public class ReportModel(SurveyStore store, ResponseService responses) : PageModel
{
    public static readonly string[] Reasons = ["phishing", "spam", "hate", "personal", "other"];
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? Details { get; set; }
    public bool ReasonMissing { get; private set; }
    public bool Sent { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken ct) =>
        await store.GetByPublicIdAsync(id, ct) is null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync(string id, CancellationToken ct)
    {
        var survey = await store.GetByPublicIdAsync(id, ct);
        if (survey is null) return NotFound();
        if (!Reasons.Contains(Reason))
        {
            ReasonMissing = true;
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return Page();
        }
        var details = FormLogic.CleanText(Details, allowNewLines: true);
        await responses.ReportAsync(survey.SurveyID, Reason!, details is null ? null : VisibleText.Truncate(details, 1000), ct);
        Sent = true;
        return Page();
    }
}
