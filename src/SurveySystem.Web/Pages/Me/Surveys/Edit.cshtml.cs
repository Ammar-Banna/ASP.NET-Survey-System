using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Me.Surveys;

public class EditModel(SurveyStore store, Loc loc, IOptions<PlatformOptions> platform) : SurveyPageModel(store)
{
    public string BootJson { get; private set; } = "{}";
    public string PublishedJson { get; private set; } = "";
    public bool HasUnpublishedChanges { get; private set; }
    public List<ValidationIssue> PublishIssues { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        await PrepareAsync(ct);
        return Page();
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        var culture = Loc.CurrentCulture;
        var strings = loc.Keys("en").Where(k => k.StartsWith("Builder.", StringComparison.Ordinal) || k.StartsWith("Respond.Mood.", StringComparison.Ordinal))
                         .ToDictionary(k => k, k => loc.Get(culture, k));
        var draft = FormDefinition.Parse(Survey.DraftJson);
        if (Survey.PublishedVersion is int v && await Store.GetVersionAsync(Survey.SurveyID, v, ct) is { } published)
        {
            PublishedJson = published.ToJson();
            HasUnpublishedChanges = PublishedJson != draft.ToJson();
        }
        var limits = platform.Value;
        // Serialised with the default JSON encoder: <, >, & and quotes are \u-escaped, so the block can't break out of <script>.
        BootJson = JsonSerializer.Serialize(new
        {
            definition = JsonDocument.Parse(draft.ToJson()).RootElement,
            strings,
            types = QuestionTypes.All,
            accents = DefinitionValidator.Accents,
            limits = new { limits.MaxQuestions, limits.MaxOptions, limits.MaxMatrixRows, maxSections = DefinitionValidator.MaxSections },
            uiCulture = culture,
            isNew = Request.Query.ContainsKey("new"),
        });
    }

    public async Task<IActionResult> OnPostPublishAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        var (version, issues) = await Store.PublishAsync(OwnerId, id, ct);
        if (version is null)
        {
            PublishIssues = issues;
            await PrepareAsync(ct);
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return Page();
        }
        TempData["Flash"] = version == 1 ? "Flash.Published" : "Flash.Republished";
        return Redirect($"/Me/Surveys/{id}/Share");
    }

    public async Task<IActionResult> OnPostDuplicateAsync(int id, CancellationToken ct)
    {
        if (!await LoadAsync(id, ct)) return NotFound();
        var copy = await Store.DuplicateAsync(OwnerId, id, loc["Builder.CopySuffix"], ct);
        if (copy is null)
        {
            TempData["FlashError"] = await Store.StorageFullAsync(ct) ? "Storage.Full.Title" : "Me.QuotaFull.Title";
            return Redirect($"/Me/Surveys/{id}/Edit");
        }
        TempData["Flash"] = "Flash.Duplicated";
        return Redirect($"/Me/Surveys/{copy}/Edit");
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id, CancellationToken ct)
    {
        if (!await Store.DeleteAsync(OwnerId, id, ct)) return NotFound();
        TempData["Flash"] = "Flash.SurveyDeleted";
        TempData["UndoId"] = id;
        return Redirect("/Me");
    }
}
