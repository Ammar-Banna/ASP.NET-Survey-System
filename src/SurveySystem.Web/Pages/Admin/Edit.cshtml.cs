using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.Admin;

public class EditModel(ResponsesRepository repo, AuditLog audit) : PageModel
{
    [BindProperty] public string? FullName { get; set; }
    [BindProperty] public string? Email { get; set; }
    [BindProperty] public string? RowVersion { get; set; }
    public ResponseDetail? Detail { get; private set; }
    public Dictionary<string, string> Errors { get; } = new();
    public bool Conflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        Detail = await repo.GetAsync(id, Loc.CurrentCulture, ct);
        if (Detail is null) return NotFound();
        FullName = Detail.FullName;
        Email = Detail.Email;
        RowVersion = Convert.ToBase64String(Detail.RowVer);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, CancellationToken ct)
    {
        Detail = await repo.GetAsync(id, Loc.CurrentCulture, ct);
        if (Detail is null) return NotFound();

        var name = InputRules.NormalizeName(FullName);
        var email = InputRules.NormalizeEmail(Email);
        if (name is null) Errors["FullName"] = string.IsNullOrWhiteSpace(FullName) ? "Error.Name.Required" : "Error.Name.Invalid";
        if (email is null) Errors["Email"] = string.IsNullOrWhiteSpace(Email) ? "Error.Email.Required" : "Error.Email.Invalid";
        byte[]? rv = null;
        try { rv = Convert.FromBase64String(RowVersion ?? ""); } catch (FormatException) { }
        if (rv is not { Length: 8 }) Errors["Form"] = "Error.Form.Expired";
        if (Errors.Count > 0) { Response.StatusCode = 422; return Page(); }

        switch (await repo.UpdateAsync(id, name!, email!, rv!, ct))
        {
            case UpdateOutcome.Updated:
                await audit.WriteAsync(User.Identity?.Name, "response-edit", id);
                TempData["Flash"] = "Flash.Updated";
                return LocalRedirect("/Admin");
            case UpdateOutcome.NotFound:
                return NotFound();
            case UpdateOutcome.DuplicateEmail:
                Errors["Email"] = "Error.Email.Duplicate";
                Response.StatusCode = 409;
                return Page();
            default:
                Conflict = true;
                RowVersion = Convert.ToBase64String(Detail.RowVer);
                Response.StatusCode = 409;
                return Page();
        }
    }
}
