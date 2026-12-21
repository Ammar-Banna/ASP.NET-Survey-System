using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Pages.Admin;

/// <summary>What the owner checks first when something looks wrong: version, storage, alerts, daily activity, errors.</summary>
public class HealthModel(OpsReport report, StorageGuard storage, IOptions<AlertOptions> alerts) : PageModel
{
    public IReadOnlyList<DailyCount> Daily { get; private set; } = [];
    public IReadOnlyList<ErrorGroup> Errors { get; private set; } = [];
    public StorageStatus Storage { get; private set; } = StorageStatus.Unlimited;
    public string? AlertsTo => string.IsNullOrWhiteSpace(alerts.Value.AdminEmail) ? null : Pii.MaskEmail(alerts.Value.AdminEmail.Trim());
    public int AlertsPerDay => alerts.Value.MaxPerDay;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Storage = await storage.GetAsync(ct);
        Daily = await report.DailyAsync(ct);
        Errors = await report.ErrorsAsync(ct);
    }
}
