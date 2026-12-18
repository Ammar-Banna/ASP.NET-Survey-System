using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Admin;

public class DeleteModel(ResponsesRepository repo, AuditLog audit) : PageModel
{
    public ResponseDetail? Detail { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        Detail = await repo.GetAsync(id, Loc.CurrentCulture, ct);
        return Detail is null ? NotFound() : Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken ct)
    {
        // Idempotent: deleting an already-deleted row is reported, not an error page.
        var deleted = await repo.DeleteAsync(id, ct);
        if (deleted) await audit.WriteAsync(User.Identity?.Name, "response-delete", id);
        TempData["Flash"] = deleted ? "Flash.Deleted" : "Flash.AlreadyDeleted";
        return LocalRedirect("/Admin");
    }
}
