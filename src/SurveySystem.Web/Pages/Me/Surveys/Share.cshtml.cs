using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Pages.Me.Surveys;

public class ShareModel(SurveyStore store, IOptions<SurveyOptions> options, IOptions<PlatformOptions> platform) : SurveyPageModel(store)
{
    public string ShareUrl { get; private set; } = "";
    public string QrDataUri { get; private set; } = "";
    public int PlatformMax => platform.Value.MaxResponsesPerSurvey;

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        ShareUrl = options.Value.PublicBaseUrl.TrimEnd('/') + "/s/" + Survey.PublicId;
        QrDataUri = Qr.DataUri(ShareUrl);
        return Page();
    }

    public async Task<IActionResult> OnPostToggleAsync(int id, bool open, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        await Store.SetOpenAsync(OwnerId, id, open, ct);
        if (open && (await Store.GetAsync(OwnerId, id, ct))?.AcceptsResponses(PlatformMax) != true)
            TempData["FlashError"] = "Flash.StillClosed"; // switched on, but the close date or the limit still stops answers
        else TempData["Flash"] = open ? "Flash.Reopened" : "Flash.Closed";
        return Redirect($"/Me/Surveys/{id}/Share");
    }

    /// <summary>The browser sends local time plus its UTC offset (minutes, JS convention); stored as UTC.</summary>
    public async Task<IActionResult> OnPostSettingsAsync(int id, int? maxResponses, string? closeAt, int offset, bool publicResults, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        DateTime? closeUtc = null;
        DateTime local = default;
        var badDate = !string.IsNullOrWhiteSpace(closeAt) &&
            !DateTime.TryParseExact(closeAt, ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out local);
        if (badDate || !ModelState.IsValid)
        {
            TempData["FlashError"] = "Flash.SettingsInvalid"; // keep the old limits rather than quietly removing them
            return Redirect($"/Me/Surveys/{id}/Share");
        }
        if (!string.IsNullOrWhiteSpace(closeAt))
            closeUtc = DateTime.SpecifyKind(local.AddMinutes(Math.Clamp(offset, -840, 840)), DateTimeKind.Utc);
        await Store.UpdateSettingsAsync(OwnerId, id, maxResponses, closeUtc, publicResults, ct);
        TempData["Flash"] = "Flash.SettingsSaved";
        return Redirect($"/Me/Surveys/{id}/Share");
    }
}
