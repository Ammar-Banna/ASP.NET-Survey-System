using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;
using SurveySystem.Web.Pages.Shared;

namespace SurveySystem.Web.Pages.S;

public enum AnswerState { Open, Closed, Unavailable, AlreadyAnswered }

[RequestSizeLimit(FormsEndpoints.MaxBuilderBody)]
public class AnswerModel(SurveyStore store, ResponseService responses, IOptions<PlatformOptions> platform,
                         StorageGuard storage, IDataProtectionProvider dp, ILogger<AnswerModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)] public string Id { get; set; } = "";
    public AnswerState State { get; private set; }
    public FormView? View { get; private set; }
    public string Title { get; private set; } = "";
    public string PublicId => Id;
    public bool PublicResults { get; private set; }
    public bool Owner { get; private set; }
    public int Minutes { get; private set; }

    public static ITimeLimitedDataProtector DoneProtector(IDataProtectionProvider dp) =>
        dp.CreateProtector("SurveySystem.Forms.Done.v1").ToTimeLimitedDataProtector();

    private async Task<(SurveyRecord?, FormDefinition?)> LoadAsync(CancellationToken ct)
    {
        var survey = await store.GetByPublicIdAsync(Id, ct);
        if (survey?.PublishedVersion is not int version) return (null, null); // unknown or never published: 404
        var def = await store.GetVersionAsync(survey.SurveyID, version, ct);
        if (def is null) return (null, null);
        Title = def.T(def.Title, Loc.CurrentCulture);
        PublicResults = survey.PublicResults;
        Owner = Kinds.IsMember(User) && MemberSignIn.Id(User) == survey.OwnerID;
        Minutes = FormLogic.EstimatedMinutes(def);
        if (survey.Status == SurveyStatus.Suspended) State = AnswerState.Unavailable;
        else if (!survey.AcceptsResponses(platform.Value.MaxResponsesPerSurvey) || await storage.IsFullAsync(ct)) State = AnswerState.Closed;
        return (survey, def);
    }

    private string? BrowserId(bool create)
    {
        if (Request.Cookies.TryGetValue(ResponseService.BrowserCookie, out var rid) && rid.Length is >= 16 and <= 64) return rid;
        if (!create) return null;
        rid = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        Response.Cookies.Append(ResponseService.BrowserCookie, rid, new CookieOptions
        {
            HttpOnly = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromDays(365), IsEssential = true, Path = "/s",
        });
        return rid;
    }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var (survey, def) = await LoadAsync(ct);
        if (survey is null) return NotFound();
        if (State == AnswerState.Unavailable) { Response.StatusCode = StatusCodes.Status410Gone; return Page(); }
        if (State != AnswerState.Open) return Page();
        if (def!.Settings.Dedup == DedupModes.Browser)
        {
            var rid = BrowserId(create: true);
            if (await responses.AlreadyAnsweredAsync(survey.SurveyID, rid, ct)) { State = AnswerState.AlreadyAnswered; return Page(); }
        }
        View = new FormView { Definition = def, Culture = Loc.CurrentCulture, Action = $"/s/{Id}" };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var (survey, def) = await LoadAsync(ct);
        if (survey is null) return NotFound();
        if (State == AnswerState.Unavailable) { Response.StatusCode = StatusCodes.Status410Gone; return Page(); }
        if (State != AnswerState.Open) { Response.StatusCode = StatusCodes.Status409Conflict; return Page(); }

        RespondResult result;
        try
        {
            var browser = BrowserId(create: def!.Settings.Dedup == DedupModes.Browser);
            result = await responses.SubmitAsync(survey, def, Request.Form, Loc.CurrentCulture, browser, ct);
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or TimeoutException)
        {
            logger.LogError(ex, "Answer submit failed: database unavailable");
            View = new FormView
            {
                Definition = def!, Culture = Loc.CurrentCulture, Action = $"/s/{Id}", Posted = Request.Form, Token = Request.Form["token"].ToString(),
                Errors = new Dictionary<string, string> { ["form"] = "Survey.Unavailable.Body" },
            };
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            Response.Headers.RetryAfter = "10";
            return Page();
        }

        switch (result.Outcome)
        {
            case RespondOutcome.Created:
            case RespondOutcome.Replayed when result.ResponseId is not null:
                var r = DoneProtector(dp).Protect($"{result.ResponseId}|{survey.SurveyID}", TimeSpan.FromHours(2));
                return Redirect($"/s/{Id}/done?r={Uri.EscapeDataString(r)}");
            case RespondOutcome.Duplicate:
                State = AnswerState.AlreadyAnswered;
                Response.StatusCode = StatusCodes.Status409Conflict;
                return Page();
            case RespondOutcome.Closed:
                State = AnswerState.Closed;
                Response.StatusCode = StatusCodes.Status409Conflict;
                return Page();
            default:
                var token = Guid.TryParse(Request.Form["token"], out _) ? Request.Form["token"].ToString() : Guid.NewGuid().ToString("N");
                View = new FormView
                {
                    Definition = def!, Culture = Loc.CurrentCulture, Action = $"/s/{Id}", Posted = Request.Form, Errors = result.Errors ?? [], Token = token,
                    Started = long.TryParse(Request.Form["started"], out var st) ? st : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                };
                Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                return Page();
        }
    }
}
