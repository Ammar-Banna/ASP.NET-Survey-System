using System.Text.Json;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Accounts;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;
using SurveySystem.Web.Localization;

namespace SurveySystem.Web.Features.Notifications;

/// <summary>Values of dbo.OutboxMessages.MessageType. Stored in rows: never rename one.</summary>
public static class MessageTypes
{
    public const string AccountVerify = "account-verify";
    public const string AccountExists = "account-exists";
    public const string PasswordReset = "password-reset";
    public const string AdminAlert = "admin-alert";
    public const string SurveyConfirmation = "survey-confirmation";
}

/// <summary>A message claimed from the outbox, ready to be written out and sent.</summary>
public sealed record QueuedMessage(long MessageID, string MessageType, string Payload, int Attempts, string DedupKey);

/// <summary>Turns a queued message into the e-mail a person reads, in their language.</summary>
public sealed class MailComposer(Loc loc, IOptions<EmailOptions> emailOptions, IOptions<SurveyOptions> surveyOptions, AccountTokens tokens)
{
    private string BaseUrl => surveyOptions.Value.PublicBaseUrl.TrimEnd('/');

    public OutgoingEmail Compose(QueuedMessage message)
    {
        var (to, subject, text) = message.MessageType switch
        {
            MessageTypes.AccountVerify => AccountMail(message, "Verify"),
            MessageTypes.AccountExists => AccountMail(message, "Exists"),
            MessageTypes.PasswordReset => AccountMail(message, "Reset"),
            MessageTypes.AdminAlert => Alert(message),
            MessageTypes.SurveyConfirmation => Confirmation(message),
            _ => throw new InvalidOperationException($"Unknown outbox message type '{message.MessageType}'."),
        };
        return new OutgoingEmail(to, subject, text, MessageId(message));
    }

    private (string To, string Subject, string Text) AccountMail(QueuedMessage message, string kind)
    {
        var mail = JsonSerializer.Deserialize<AccountEmail>(message.Payload)!;
        var culture = Culture(mail.Culture);
        var greeting = mail.Name.Length == 0
            ? loc.Get(culture, "Email.Greeting")
            : loc.Get(culture, "Email.Hello").Replace("{0}", mail.Name, StringComparison.Ordinal);
        return (mail.To, loc.Get(culture, $"Email.{kind}.Subject"), Paragraphs(
            greeting,
            loc.Get(culture, $"Email.{kind}.Body"),
            // Encrypted when queued; only the app (not a database reader) can turn it back into a usable URL.
            BaseUrl + tokens.UnprotectLink(mail.ProtectedLink),
            loc.Get(culture, $"Email.{kind}.Footer"),
            Signature()));
    }

    /// <summary>Admin-only and English: it reports a problem, not a user's data (messages are scrubbed when logged).</summary>
    private (string To, string Subject, string Text) Alert(QueuedMessage message)
    {
        var alert = JsonSerializer.Deserialize<AlertEmail>(message.Payload)!;
        return (alert.To, $"[{emailOptions.Value.FromName}] {alert.Subject}",
            Paragraphs(alert.Body, BaseUrl + "/Admin/Health", "At most one alert per problem per day is sent."));
    }

    private (string To, string Subject, string Text) Confirmation(QueuedMessage message)
    {
        var mail = JsonSerializer.Deserialize<ConfirmationEmail>(message.Payload)!;
        var culture = Culture(mail.Culture);
        return (mail.To, loc.Get(culture, "Email.Subject"), Paragraphs(
            // No name: anyone can type any address, and their text must not reach a stranger's inbox.
            loc.Get(culture, "Email.Greeting"),
            loc.Get(culture, "Email.Body"),
            loc.Get(culture, "Email.WhyReceived"),
            loc.Get(culture, "Email.Privacy").Replace("{0}", BaseUrl + "/Privacy", StringComparison.Ordinal),
            Signature()));
    }

    /// <summary>The same for every attempt, so a mail server can recognise a repeated delivery.</summary>
    private string MessageId(QueuedMessage message)
    {
        var from = emailOptions.Value.FromAddress;
        var domain = from.Contains('@') ? from[(from.IndexOf('@') + 1)..] : "localhost";
        return $"{message.DedupKey.Replace(':', '-')}@{domain}";
    }

    private string Signature()
    {
        var e = emailOptions.Value;
        return string.IsNullOrWhiteSpace(e.SenderPostalAddress) ? e.FromName : e.FromName + "\n" + e.SenderPostalAddress;
    }

    private static string Culture(string culture) => culture == "ar" ? "ar" : "en";

    private static string Paragraphs(params string[] parts) => string.Join("\n\n", parts);
}
