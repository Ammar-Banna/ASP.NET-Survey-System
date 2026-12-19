using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

[Collection("sql")]
public abstract class IntegrationBase(SqlServerFixture sql) : IAsyncLifetime
{
    protected SqlServerFixture Sql { get; } = sql;
    protected AppFactory App { get; private set; } = null!;
    protected virtual IDictionary<string, string?>? Overrides => null;
    protected virtual Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? Services => null;

    public async Task InitializeAsync()
    {
        var cs = await Sql.CreateDatabaseAsync();
        App = new AppFactory(cs, Overrides) { ConfigureServices = Services };
        _ = App.Server; // boot: runs migrations + bootstrap admin
    }

    public async Task DisposeAsync()
    {
        await App.DisposeAsync();
        await Sql.DropDatabaseAsync(App.ConnectionString);
    }

    protected static (string, string)[] SurveyFields(string token, string afToken, string email = "sara@example.com", string name = "Sara Ahmed",
                                                     string age = "3", string gender = "2", string country = "1", bool consent = true, params string[] skills)
    {
        var f = new List<(string, string)>
        {
            ("__RequestVerificationToken", afToken), ("Input.SubmissionToken", token), ("Input.Email", email), ("Input.FullName", name),
            ("Input.AgeId", age), ("Input.GenderId", gender), ("Input.CountryId", country),
        };
        if (consent) f.Add(("Input.Consent", "true"));
        f.AddRange(skills.Select(s => ("Input.SkillIds", s)));
        return f.ToArray();
    }

    protected async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string email = "sara@example.com", string name = "Sara Ahmed", string age = "3", bool consent = true, string? reuseToken = null, params string[] skills)
    {
        var (html, af) = await Html.GetFormAsync(client, "/skills");
        var token = reuseToken ?? Html.SubmissionToken(html);
        return await client.PostAsync("/skills", Html.Form(SurveyFields(token, af, email, name, age, consent: consent, skills: skills)));
    }

    protected async Task<HttpClient> LoggedInAdminAsync(string user = AppFactory.AdminUser, string password = AppFactory.AdminPassword)
    {
        var client = App.Browser();
        var (_, af) = await Html.GetFormAsync(client, "/Admin/Login");
        var res = await client.PostAsync("/Admin/Login", Html.Form(("__RequestVerificationToken", af), ("UserName", user), ("Password", password)));
        Assert.Equal(System.Net.HttpStatusCode.Redirect, res.StatusCode);
        return client;
    }
}
