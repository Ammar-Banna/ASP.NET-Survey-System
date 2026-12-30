using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

/// <summary>Payload of account e-mails in the outbox. The link is encrypted, so a database reader cannot use it.</summary>
public sealed record AccountEmail(string To, string Name, string Culture, string ProtectedLink);

/// <summary>A kind of e-mailed link: what it is for, how long it lives, and which message and page it uses.</summary>
public sealed record LinkKind(string Purpose, TimeSpan Lifetime, string MessageType, string Page)
{
    public static readonly LinkKind Verify = new("verify", TimeSpan.FromHours(24), MessageTypes.AccountVerify, "/Account/Verify");
    public static readonly LinkKind Reset = new("reset", TimeSpan.FromHours(1), MessageTypes.PasswordReset, "/Account/Reset");
}

/// <summary>
/// Links in account e-mails: single-use random tokens, of which only the hash is stored. Every method takes part in the
/// caller's transaction, so the account, its token and the queued message change together.
/// </summary>
public sealed class AccountTokens(IDataProtectionProvider dataProtection, AppMetrics metrics)
{
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    private readonly IDataProtector _links = dataProtection.CreateProtector("SurveySystem.Account.MailLink.v1");

    public string ProtectLink(string pathAndQuery) => _links.Protect(pathAndQuery);

    public string UnprotectLink(string protectedLink) => _links.Unprotect(protectedLink);

    public static byte[]? Hash(string? token) =>
        string.IsNullOrEmpty(token) || token.Length > 100 ? null : SHA256.HashData(Encoding.ASCII.GetBytes(token));

    /// <summary>Queues a link for an existing account, unless one was queued a moment ago.</summary>
    public async Task SendAgainAsync(SqlConnection c, SqlTransaction tx, Account account, LinkKind kind)
    {
        // Serialise on the account row so two parallel resends can't both pass the cooldown check.
        await c.ExecuteAsync("SELECT 1 FROM dbo.Accounts WITH (UPDLOCK, ROWLOCK) WHERE AccountID = @id", new { id = account.AccountID }, tx);
        var last = await c.ExecuteScalarAsync<DateTime?>(
            "SELECT MAX(CreatedAt) FROM dbo.AccountTokens WHERE AccountID = @id AND Purpose = @purpose",
            new { id = account.AccountID, purpose = kind.Purpose }, tx);
        if (last is not null && DateTime.UtcNow - DateTime.SpecifyKind(last.Value, DateTimeKind.Utc) < ResendCooldown)
        {
            metrics.Account("cooldown");
            return;
        }
        var name = account.EmailVerifiedAt is null ? "" : account.DisplayName;
        await SendAsync(c, tx, kind, account.AccountID, account.Email, name, account.Culture);
    }

    /// <param name="name">Empty until the address is confirmed: a stranger's text must not travel in mail to someone else.</param>
    public async Task SendAsync(SqlConnection c, SqlTransaction tx, LinkKind kind, int accountId, string email, string name, string culture)
    {
        var token = await CreateAsync(c, tx, accountId, kind);
        var dedup = $"{kind.MessageType}:{Convert.ToHexString(Hash(token)!)[..32]}";
        await EnqueueAsync(c, tx, kind.MessageType, dedup, new AccountEmail(email, name, culture, ProtectLink($"{kind.Page}?token={token}")));
    }

    /// <summary>A fresh token, without sending it anywhere.</summary>
    public static async Task<string> CreateAsync(SqlConnection c, SqlTransaction tx, int accountId, LinkKind kind)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await c.ExecuteAsync("""
            INSERT INTO dbo.AccountTokens (TokenHash, AccountID, Purpose, ExpiresAt)
            VALUES (@hash, @accountId, @purpose, DATEADD(SECOND, @seconds, SYSUTCDATETIME()))
            """, new { hash = Hash(token), accountId, purpose = kind.Purpose, seconds = (int)kind.Lifetime.TotalSeconds }, tx);
        return token;
    }

    /// <summary>Uses a token up and returns its account, or null when it is unknown, used or expired.</summary>
    public static async Task<int?> ConsumeAsync(SqlConnection c, SqlTransaction tx, string? token, LinkKind kind, CancellationToken ct)
    {
        if (Hash(token) is not { } hash) return null;
        // Atomic single use: only one caller can flip UsedAt from NULL.
        return await c.ExecuteScalarAsync<int?>(new CommandDefinition("""
            UPDATE dbo.AccountTokens SET UsedAt = SYSUTCDATETIME()
            OUTPUT INSERTED.AccountID
            WHERE TokenHash = @hash AND Purpose = @purpose AND UsedAt IS NULL AND ExpiresAt > SYSUTCDATETIME()
            """, new { hash, purpose = kind.Purpose }, tx, cancellationToken: ct));
    }

    public static Task EnqueueAsync(SqlConnection c, SqlTransaction tx, string type, string dedup, AccountEmail payload) =>
        c.ExecuteAsync("""
            INSERT INTO dbo.OutboxMessages (MessageType, Payload, DedupKey)
            SELECT @type, @payload, @dedup WHERE NOT EXISTS (SELECT 1 FROM dbo.OutboxMessages WHERE DedupKey = @dedup)
            """, new { type, payload = JsonSerializer.Serialize(payload), dedup = Db.Key(dedup) }, tx);
}
