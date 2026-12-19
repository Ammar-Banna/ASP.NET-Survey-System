using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Forms;

namespace SurveySystem.Web.Pages.S;

public class ReportModel(SurveyStore store, ResponseService responses) : PageModel
{
    public static readonly string[] Reasons = ["phishing", "spam", "hate", "personal", "other"];
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public string? Details { get; set; }
    public bool Sent { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken ct) =>
        await store.GetByPublicIdAsync(id, ct) is null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync(string id, CancellationToken ct)
    {
        var survey = await store.GetByPublicIdAsync(id, ct);
        if (survey is null) return NotFound();
        if (Reason is not null && Reasons.Contains(Reason))
            await responses.ReportAsync(survey.SurveyID, Reason, FormLogic.CleanText(Details, allowNewLines: true) is { } d ? d[..Math.Min(d.Length, 1000)] : null, ct);
        Sent = true;
        return Page();
    }
}
