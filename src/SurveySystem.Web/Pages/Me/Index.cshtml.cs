using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Pages.Me;

public class IndexModel(SurveyStore store, IOptions<PlatformOptions> platform) : PageModel
{
    public IReadOnlyList<SurveyRecord> Surveys { get; private set; } = [];
    public int Max => platform.Value.MaxSurveysPerAccount;
    public string Name => User.FindFirstValue(ClaimTypes.Name) ?? "";
    public bool Welcome { get; private set; }

    public IReadOnlyList<TrashedSurvey> Trash { get; private set; } = [];
    public int? UndoId { get; private set; }

    public async Task OnGetAsync(bool welcome, CancellationToken ct)
    {
        Welcome = welcome;
        UndoId = TempData["UndoId"] as int?;
        Surveys = await store.ListAsync(MemberSignIn.Id(User), ct);
        Trash = await store.TrashAsync(MemberSignIn.Id(User), ct);
    }

    public async Task<IActionResult> OnPostRestoreAsync(int id, CancellationToken ct)
    {
        switch (await store.RestoreAsync(MemberSignIn.Id(User), id, ct))
        {
            case RestoreOutcome.NotFound: return NotFound();
            case RestoreOutcome.QuotaFull: TempData["FlashError"] = "Trash.Restore.Full"; break;
            default: TempData["Flash"] = "Trash.Restored"; break;
        }
        return Redirect("/Me");
    }
}
