using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SurveySystem.Tests.Infrastructure;

namespace SurveySystem.Tests.Integration;

/// <summary>What an attacker sees when probing for files and errors.</summary>
public class AttackSurfaceTests(SqlServerFixture sql) : IntegrationBase(sql)
{
    private const string SecretInException = "Password=Leaked-Secret-123";

    // Adds a route that fails with a secret in the message, behind the app's real exception handler.
    protected override Action<IServiceCollection>? Services => s => s.AddSingleton<IStartupFilter>(new ThrowingRoute());

    private sealed class ThrowingRoute : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map("/test-boom", b => b.Run(_ => throw new InvalidOperationException("db failed: " + SecretInException)));
        };
    }

    [Theory]
    [InlineData("/appsettings.json")]
    [InlineData("/appsettings.Production.json")]
    [InlineData("/web.config")]
    [InlineData("/SurveySystem.Web.dll")]
    [InlineData("/.git/config")]
    [InlineData("/wwwroot/../appsettings.json")]
    public async Task Server_files_are_not_served(string path)
    {
        var res = await App.Browser().GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.DoesNotContain("ConnectionStrings", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Errors_show_no_stack_trace_or_secret()
    {
        var res = await App.Browser().GetAsync("/test-boom");
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.DoesNotContain(SecretInException, body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain(" at ", body.Replace(" at a ", "", StringComparison.Ordinal)); // no stack frames
    }
}
