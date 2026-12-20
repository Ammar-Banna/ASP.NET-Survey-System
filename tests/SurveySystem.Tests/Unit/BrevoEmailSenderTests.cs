using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Infrastructure;
using Xunit;

namespace SurveySystem.Tests.Unit;

public class BrevoEmailSenderTests
{
    private sealed class CaptureHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string Body = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent("{}") };
        }
    }

    private static (BrevoEmailSender Sender, CaptureHandler Handler) Create(HttpStatusCode status)
    {
        var handler = new CaptureHandler(status);
        var options = Options.Create(new EmailOptions
        {
            Provider = "Brevo",
            FromAddress = "sender@example.com",
            FromName = "Survey System",
            Brevo = new BrevoOptions { ApiKey = "test-key" },
        });
        return (new BrevoEmailSender(new HttpClient(handler), options), handler);
    }

    [Fact]
    public async Task Posts_the_message_to_the_Brevo_API_with_the_key_header()
    {
        var (sender, handler) = Create(HttpStatusCode.Created);

        await sender.SendAsync(new OutgoingEmail("to@example.org", "Hello", "Body text", "<id@x>"), CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://api.brevo.com/v3/smtp/email", handler.Request.RequestUri!.ToString());
        Assert.Equal("test-key", Assert.Single(handler.Request.Headers.GetValues("api-key")));

        using var json = JsonDocument.Parse(handler.Body);
        var root = json.RootElement;
        Assert.Equal("sender@example.com", root.GetProperty("sender").GetProperty("email").GetString());
        Assert.Equal("Survey System", root.GetProperty("sender").GetProperty("name").GetString());
        Assert.Equal("to@example.org", root.GetProperty("to")[0].GetProperty("email").GetString());
        Assert.Equal("Hello", root.GetProperty("subject").GetString());
        Assert.Equal("Body text", root.GetProperty("textContent").GetString());
    }

    [Fact]
    public async Task A_rejected_request_throws_so_the_outbox_retries_it()
    {
        var (sender, _) = Create(HttpStatusCode.Unauthorized);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            sender.SendAsync(new OutgoingEmail("to@example.org", "Hello", "Body", "<id@x>"), CancellationToken.None));
    }
}
