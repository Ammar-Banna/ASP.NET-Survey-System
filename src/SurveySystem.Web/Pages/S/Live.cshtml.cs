using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Forms;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Pages.S;

public sealed record LiveFragment(SurveyResults Results, IReadOnlyList<QuestionResultView> Questions);

/// <summary>Big-screen results with a QR code. Visible to the owner, or to everyone when the owner made results public.</summary>
public class LiveModel(SurveyStore store, ResultsService results, IOptions<SurveyOptions> options) : PageModel
{
    public string PublicId { get; private set; } = "";
    public string Title { get; private set; } = "";
    public string Accent { get; private set; } = "blue";
    public string QrDataUri { get; private set; } = "";
    public string ShortUrl { get; private set; } = "";
    public LiveFragment Fragment { get; private set; } = null!;

    private async Task<SurveyRecord?> LoadAsync(string id, CancellationToken ct)
    {
        var survey = await store.GetByPublicIdAsync(id, ct);
        if (survey?.PublishedVersion is null || survey.Status == SurveyStatus.Suspended) return null;
        var owner = Kinds.IsMember(User) && MemberSignIn.Id(User) == survey.OwnerID;
        if (!owner && !survey.PublicResults) return null; // private results look exactly like a missing survey
        PublicId = survey.PublicId;
        var data = await results.GetAsync(survey, Loc.CurrentCulture, null, null, ct);
        // A live wall is projected or public: raw text answers never appear on it (the owner still gets the word cloud),
        // and a quiz keeps its answer key to itself while people can still answer.
        var open = survey.AcceptsResponses(store.Limits.MaxResponsesPerSurvey);
        Fragment = new LiveFragment(data, data.Questions.Where(q => !q.Retired)
            .Select(q => new QuestionResultView(q, Loc.CurrentCulture, data.Responses, ShowTexts: false, ShowWords: owner, ShowCorrect: !open)).ToList());
        Title = Fragment.Results.Latest is { } d ? d.T(d.Title, Loc.CurrentCulture) : survey.Title;
        Accent = Fragment.Results.Latest?.Settings.Accent ?? "blue";
        return survey;
    }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken ct)
    {
        if (await LoadAsync(id, ct) is null) return NotFound();
        var url = options.Value.PublicBaseUrl.TrimEnd('/') + "/s/" + PublicId;
        ShortUrl = url.Replace("https://", "", StringComparison.Ordinal).Replace("http://", "", StringComparison.Ordinal);
        QrDataUri = Qr.DataUri(url, 6);
        return Page();
    }

    public async Task<IActionResult> OnGetFragmentAsync(string id, CancellationToken ct)
    {
        if (await LoadAsync(id, ct) is null) return NotFound();
        return Partial("_LiveFragment", Fragment);
    }
}
