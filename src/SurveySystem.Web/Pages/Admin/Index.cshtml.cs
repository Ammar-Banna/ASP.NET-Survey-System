using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Admin;

public class IndexModel(ResponsesRepository repo) : PageModel
{
    [FromQuery(Name = "q")] public string? Search { get; set; }
    [FromQuery(Name = "page")] public int PageNumber { get; set; } = 1;

    public PagedResult<ResponseRow> Results { get; private set; } = null!;
    public DashboardStats Stats { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken ct)
    {
        // Independent queries run in parallel (separate pooled connections).
        var results = repo.ListAsync(Search, PageNumber, Loc.CurrentCulture, ct);
        var stats = repo.StatsAsync(Loc.CurrentCulture, ct);
        await Task.WhenAll(results, stats);
        Results = results.Result;
        Stats = stats.Result;
    }

    /// <summary>Partial for debounced live search: only the results region is re-rendered.</summary>
    public async Task<IActionResult> OnGetRowsAsync(CancellationToken ct)
    {
        Results = await repo.ListAsync(Search, PageNumber, Loc.CurrentCulture, ct);
        return Partial("_ResponsesTable", this);
    }
}
