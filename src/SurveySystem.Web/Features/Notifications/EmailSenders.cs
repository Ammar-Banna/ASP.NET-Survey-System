using System.Net.Http.Json;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Notifications;

public sealed record OutgoingEmail(string To, string Subject, string TextBody, string MessageId);

public interface IEmailSender
{
    Task SendAsync(OutgoingEmail email, CancellationToken ct);
}

/// <summary>Development: logs a masked summary only (never the address or body).</summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        logger.LogInformation("[dev-mail] to {To} subject {Subject}", Pii.MaskEmail(email.To), email.Subject);
        return Task.CompletedTask;
    }
}

/// <summary>Tests/E2E: writes .eml files to a drop folder.</summary>
public sealed class FileEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        Directory.CreateDirectory(options.Value.FileDirectory);
        var message = EmailComposer.ToMime(email, options.Value);
        var path = Path.Combine(options.Value.FileDirectory, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.eml");
        await message.WriteToAsync(path, ct);
    }
}

public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var o = options.Value;
        using var client = new SmtpClient { Timeout = o.Smtp.TimeoutSeconds * 1000 };
        await client.ConnectAsync(o.Smtp.Host, o.Smtp.Port, o.Smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto, ct);
        if (!string.IsNullOrEmpty(o.Smtp.UserName))
            await client.AuthenticateAsync(o.Smtp.UserName, o.Smtp.Password ?? "", ct);
        await client.SendAsync(EmailComposer.ToMime(email, o), ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>
/// Sends through Brevo's HTTPS API (port 443) for hosts that block outgoing SMTP, such as free
/// shared hosting. A non-2xx answer throws, so the outbox retries with backoff.
/// </summary>
public sealed class BrevoEmailSender(HttpClient http, IOptions<EmailOptions> options) : IEmailSender
{
    private static readonly Uri Endpoint = new("https://api.brevo.com/v3/smtp/email");

    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var o = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new
            {
                sender = new { name = o.FromName, email = o.FromAddress },
                to = new[] { new { email = email.To } },
                subject = email.Subject,
                textContent = email.TextBody,
                headers = new Dictionary<string, string> { ["Auto-Submitted"] = "auto-generated" },
            }),
        };
        request.Headers.Add("api-key", o.Brevo.ApiKey);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
    }
}

public static class EmailComposer
{
    public static MimeMessage ToMime(OutgoingEmail email, EmailOptions o)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(o.FromName, o.FromAddress));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.Subject = email.Subject;
        // Deterministic Message-ID: if a retry re-sends after a crash, providers/clients can de-duplicate.
        message.MessageId = email.MessageId;
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.Body = new TextPart("plain") { Text = email.TextBody };
        return message;
    }
}
