using System.Security.Claims;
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

    public async Task OnGetAsync(bool welcome, CancellationToken ct)
    {
        Welcome = welcome;
        Surveys = await store.ListAsync(MemberSignIn.Id(User), ct);
    }
}
