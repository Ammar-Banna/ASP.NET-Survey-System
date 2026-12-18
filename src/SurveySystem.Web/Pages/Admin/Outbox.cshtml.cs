using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Notifications;

namespace SurveySystem.Web.Pages.Admin;

public class OutboxModel(OutboxAdmin outbox, AuditLog audit) : PageModel
{
    public OutboxSummary Summary { get; private set; } = null!;

    public async Task OnGetAsync() => Summary = await outbox.SummaryAsync();

    public async Task<IActionResult> OnPostRetryAsync(long? id)
    {
        var n = await outbox.RetryDeadAsync(id);
        await audit.WriteAsync(User.Identity?.Name, "outbox-retry", id is null ? null : (int)id, $"{n} message(s)");
        TempData["Flash"] = "Flash.Requeued";
        return RedirectToPage();
    }
}
