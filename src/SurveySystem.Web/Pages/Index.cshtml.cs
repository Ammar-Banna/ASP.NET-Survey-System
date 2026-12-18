using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages;

public class IndexModel(SurveyService survey, LookupService lookups) : PageModel
{
    [BindProperty] public SurveyInput Input { get; set; } = new();
    public Lookups Data { get; private set; } = null!;
    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();
    public bool MinorBlocked { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Data = await lookups.GetAsync(ct);
        Input.SubmissionToken = Guid.NewGuid().ToString("N");
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var result = await survey.SubmitAsync(Input, Loc.CurrentCulture, ct);
        if (result.Outcome is SubmitOutcome.Created or SubmitOutcome.Replayed)
            return RedirectToPage("/Thanks"); // Post/Redirect/Get: refresh can't re-post

        Data = await lookups.GetAsync(ct);
        MinorBlocked = result.Outcome == SubmitOutcome.Minor;
        Errors = result.Errors ?? new Dictionary<string, string>();
        // Keep the same idempotency key while the user fixes errors; issue a new one only if it was missing/invalid.
        if (Errors.ContainsKey("Form") || !Guid.TryParse(Input.SubmissionToken, out _))
            Input.SubmissionToken = Guid.NewGuid().ToString("N");
        Response.StatusCode = MinorBlocked ? StatusCodes.Status200OK : StatusCodes.Status422UnprocessableEntity;
        return Page();
    }

    public string? Error(string field) => Errors.TryGetValue(field, out var key) ? key : null;
}
