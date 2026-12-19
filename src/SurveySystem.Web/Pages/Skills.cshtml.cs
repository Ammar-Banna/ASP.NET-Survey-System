using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages;

public class SkillsModel(SurveyService survey, LookupService lookups, SurveySystem.Web.Infrastructure.AppMetrics metrics, ILogger<SkillsModel> logger) : PageModel
{
    [BindProperty] public SurveyInput Input { get; set; } = new();
    public Lookups Data { get; private set; } = null!;
    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();
    public bool MinorBlocked { get; private set; }
    public bool Unavailable { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Data = await lookups.GetAsync(ct);
        Input.SubmissionToken = Guid.NewGuid().ToString("N");
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        SubmitResult result;
        try
        {
            result = await survey.SubmitAsync(Input, Loc.CurrentCulture, ct);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or TimeoutException or InvalidOperationException { Source: "Microsoft.Data.SqlClient" })
        {
            // Database outage drill: answer 503 with the form still filled in instead of a generic error page.
            // The idempotency token is kept, so if the write did commit and only the reply was lost, the retry is a no-op.
            logger.LogError(ex, "Survey submit failed: database unavailable");
            metrics.Submission("unavailable");
            Unavailable = true;
            Data = await lookups.GetAsync(ct); // served from memory cache during the outage
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            Response.Headers.RetryAfter = "10";
            return Page();
        }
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
