using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Me;

public class NewModel(SurveyStore store, Templates templates, IOptions<PlatformOptions> platform) : PageModel
{
    public IReadOnlyList<FormTemplate> All => templates.All;
    public string Culture => Loc.CurrentCulture;
    public int Max => platform.Value.MaxSurveysPerAccount;
    public bool Full { get; private set; }
    public bool StorageFull { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Full = (await store.ListAsync(MemberSignIn.Id(User), ct)).Count >= Max;
        StorageFull = await store.StorageFullAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(string? template, CancellationToken ct)
    {
        var t = templates.Find(template);
        var def = t is null ? FormDefinition.Blank(Culture) : templates.Instantiate(t, Culture);
        var id = await store.CreateAsync(MemberSignIn.Id(User), def, ct);
        if (id is null)
        {
            TempData["FlashError"] = await store.StorageFullAsync(ct) ? "Storage.Full.Title" : "Me.QuotaFull.Title";
            return RedirectToPage();
        }
        return Redirect($"/Me/Surveys/{id}/Edit?new=1");
    }
}
