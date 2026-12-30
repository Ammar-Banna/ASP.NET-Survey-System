using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Pages.Admin;

/// <summary>Moderation for the self-service platform: abuse reports and accounts. Response content is never shown here.</summary>
public class PlatformModel(PlatformAdmin admin, AuditLog audit, StorageGuard storage, Microsoft.Extensions.Options.IOptions<SurveySystem.Web.Infrastructure.PlatformOptions> platform) : PageModel
{
    public PlatformStats Stats { get; private set; } = null!;
    public IReadOnlyList<ReportRow> Reports { get; private set; } = [];
    public IReadOnlyList<SuspendedRow> Suspended { get; private set; } = [];
    public IReadOnlyList<AccountRow> Accounts { get; private set; } = [];
    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    public StorageStatus Storage { get; private set; } = StorageStatus.Unlimited;
    public int StorageFullPercent => platform.Value.StorageFullPercent;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Stats = await admin.StatsAsync(ct);
        Storage = await storage.GetAsync(ct);
        Reports = await admin.OpenReportsAsync(ct);
        Suspended = await admin.SuspendedAsync(ct);
        Accounts = await admin.FindAccountsAsync(Q, ct);
    }

    public async Task<IActionResult> OnPostSuspendAsync(int surveyId, bool suspend, CancellationToken ct)
    {
        await admin.SetSuspendedAsync(surveyId, suspend, ct);
        await audit.WriteAsync(User.Identity?.Name, suspend ? "survey-suspend" : "survey-restore", surveyId);
        TempData["Flash"] = suspend ? "Platform.Flash.Suspended" : "Platform.Flash.Restored";
        return RedirectToPage(new { Q });
    }

    public async Task<IActionResult> OnPostDismissAsync(int reportId, CancellationToken ct)
    {
        await admin.ResolveReportAsync(reportId, ct);
        await audit.WriteAsync(User.Identity?.Name, "report-dismiss", reportId);
        TempData["Flash"] = "Platform.Flash.Dismissed";
        return RedirectToPage(new { Q });
    }

    public async Task<IActionResult> OnPostDisableAsync(int accountId, bool disable, CancellationToken ct)
    {
        await admin.SetDisabledAsync(accountId, disable, ct);
        await audit.WriteAsync(User.Identity?.Name, disable ? "account-disable" : "account-enable", accountId);
        TempData["Flash"] = disable ? "Platform.Flash.Disabled" : "Platform.Flash.Enabled";
        return RedirectToPage(new { Q });
    }
}
