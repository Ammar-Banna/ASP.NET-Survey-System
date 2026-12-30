using Microsoft.AspNetCore.Mvc;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Me.Surveys;

public class ResponsesModel(SurveyStore store, ResponseReader responses) : SurveyPageModel(store)
{
    public const int PageSize = 20;
    public List<ResponseView> Items { get; private set; } = [];
    public int Total { get; private set; }
    public int PageNumber { get; private set; } = 1;
    public int Pages => Math.Max(1, (Total + PageSize - 1) / PageSize);

    public async Task<IActionResult> OnGetAsync(int id, int p, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        PageNumber = Math.Clamp(p < 1 ? 1 : p, 1, 10_000);
        (Items, Total) = await responses.ResponsesAsync(Survey, Loc.CurrentCulture, PageNumber, PageSize, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id, long responseId, int p, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        if (await Store.DeleteResponseAsync(OwnerId, id, responseId, ct)) TempData["Flash"] = "Flash.Deleted";
        return Redirect($"/Me/Surveys/{id}/Responses?p={Math.Max(1, p)}");
    }
}
