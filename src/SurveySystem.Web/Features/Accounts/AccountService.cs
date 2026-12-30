using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

public sealed record Account(int AccountID, string Email, string DisplayName, string PasswordHash, Guid SecurityStamp, DateTime? EmailVerifiedAt,
                             bool TwoFactorEnabled, string? TotpSecretProtected, long? LastTotpStep, int FailedAccessCount, DateTime? LockoutEndUtc,
                             bool IsDisabled, string Culture, bool PasswordContested);

public enum AccountLoginOutcome { Success, RequiresTwoFactor, Unverified, Failed }

/// <summary>Result of opening a confirmation link. <paramref name="ResetToken"/> is set when a password must be chosen first.</summary>
public sealed record VerifyResult(Account? Account, string? ResetToken = null);

public sealed record AccountLoginResult(AccountLoginOutcome Outcome, Account? Account = null);

/// <summary>Payload of account e-mails in the outbox. The link is encrypted, so a database reader cannot use it.</summary>
public sealed record AccountEmail(string To, string Name, string Culture, string ProtectedLink);

/// <summary>
/// Self-service member accounts. Same primitives as admin accounts (PBKDF2 hasher, atomic DB lockout, constant work
/// for unknown e-mails, TOTP with replay protection) plus e-mail verification and password reset by single-use,
/// hashed, expiring tokens. Register, resend and reset never reveal whether an address has an account.
/// </summary>
public sealed class AccountService(Db db, IDataProtectionProvider dataProtection, IOptions<SecurityOptions> security,
                                   IOptions<SurveyOptions> survey, AppMetrics metrics, ILogger<AccountService> logger)
{
    public const string PurposeVerify = "verify";
    public const string PurposeReset = "reset";
    public static readonly TimeSpan VerifyLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    private static readonly PasswordHasher<Account> Hasher = new();
    private static readonly Account Dummy = new(0, "dummy@example.com", "dummy", Hasher.HashPassword(null!, "dummy-password-for-timing"), Guid.Empty,
                                                null, false, null, null, 0, null, false, "en", false);

    private const string Columns = "AccountID, Email, DisplayName, PasswordHash, SecurityStamp, EmailVerifiedAt, TwoFactorEnabled, TotpSecretProtected, " +
                                   "LastTotpStep, FailedAccessCount, LockoutEndUtc, IsDisabled, Culture, PasswordContested";

    private IDataProtector TotpProtector => dataProtection.CreateProtector("SurveySystem.Account.TotpSecret.v1");
    public IDataProtector LinkProtector => dataProtection.CreateProtector("SurveySystem.Account.MailLink.v1");

    public static string? ValidatePassword(string? password, string email)
    {
        if (string.IsNullOrEmpty(password) || password.Length < AdminUserService.MinPasswordLength) return "Error.Password.TooShort";
        if (password.Length > AdminUserService.MaxPasswordLength) return "Error.Password.TooLong";
        var local = email.Split('@')[0];
        if (local.Length >= 3 && password.Contains(local, StringComparison.OrdinalIgnoreCase)) return "Error.Password.ContainsEmail";
        return null;
    }

    public static string? ValidateDisplayName(string? name) =>
        InputRules.NormalizeName(name) is { } n && n.Length <= 80 ? null : "Error.DisplayName.Invalid";

    public async Task<Account?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<Account>("SELECT " + Columns + " FROM dbo.Accounts WHERE AccountID = @id", new { id });
    }

    private static Task<Account?> FindByEmailAsync(SqlConnection c, string key, SqlTransaction? tx = null) =>
        c.QuerySingleOrDefaultAsync<Account>("SELECT " + Columns + " FROM dbo.Accounts WHERE EmailNormalized = @key", new { key }, tx);

    /// <summary>Returns a field → error-key map, or null when the request was accepted (whether or not the address was new).</summary>
    /// <param name="termsVersion">The terms the person accepted (with the minimum-age confirmation); null is refused.</param>
    public async Task<Dictionary<string, string>?> RegisterAsync(string? email, string? displayName, string? password, string culture, string? termsVersion, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(termsVersion)) errors["Terms"] = "Error.Terms";
        var cleanEmail = InputRules.NormalizeEmail(email);
        if (cleanEmail is null) errors["Email"] = string.IsNullOrWhiteSpace(email) ? "Error.Email.Required" : "Error.Email.Invalid";
        if (ValidateDisplayName(displayName) is { } nameError) errors["DisplayName"] = nameError;
        if (ValidatePassword(password, cleanEmail ?? "") is { } pwError) errors["Password"] = pwError;
        if (errors.Count > 0) return errors;

        var key = InputRules.EmailKey(cleanEmail!);
        var name = InputRules.NormalizeName(displayName)!;
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var existing = await FindByEmailAsync(c, key, tx);
        if (existing is null)
        {
            int id;
            try
            {
                id = await c.ExecuteScalarAsync<int>("""
                    INSERT INTO dbo.Accounts (Email, EmailNormalized, DisplayName, PasswordHash, Culture, TermsVersion, TermsAcceptedAt)
                    OUTPUT INSERTED.AccountID VALUES (@cleanEmail, @key, @name, @hash, @culture, @termsVersion, SYSUTCDATETIME())
                    """, new { cleanEmail, key, name, hash = Hasher.HashPassword(null!, password!), culture, termsVersion }, tx);
            }
            catch (SqlException ex) when (Db.IsUniqueViolation(ex, out _))
            {
                await tx.RollbackAsync(ct);
                metrics.Account("register-race");
                // A parallel request created it: handle this one as a repeated sign-up.
                return await RegisterAsync(email, displayName, password, culture, termsVersion, ct);
            }
            await IssueTokenAsync(c, tx, id, PurposeVerify, VerifyLifetime, "account-verify", cleanEmail!, "", culture, "/Account/Verify");
            metrics.Account("registered");
        }
        else if (existing.EmailVerifiedAt is null)
        {
            // Same answer as a new address; re-send the link (within the cooldown nothing is sent).
            // A different password means a typo the first time, or two people: the mailbox owner decides when confirming.
            if (Hasher.VerifyHashedPassword(existing, existing.PasswordHash, password!) == PasswordVerificationResult.Failed)
                await c.ExecuteAsync("UPDATE dbo.Accounts SET PasswordContested = 1, DisplayName = @name, Culture = @culture WHERE AccountID = @id",
                    new { name, culture, id = existing.AccountID }, tx);
            await IssueTokenIfCooledDownAsync(c, tx, existing, PurposeVerify, VerifyLifetime, "account-verify", "/Account/Verify");
            metrics.Account("register-unverified-again");
        }
        else
        {
            // Hash like the other branches do, so the response time does not say "this address is registered".
            Hasher.VerifyHashedPassword(Dummy, Dummy.PasswordHash, password!);
            // Tell the real owner, not the requester: no enumeration, and the owner learns someone tried.
            await EnqueueAsync(c, tx, "account-exists", $"account-exists:{existing.AccountID}:{DateTime.UtcNow:yyyyMMddHH}",
                new AccountEmail(existing.Email, existing.DisplayName, existing.Culture, LinkProtector.Protect("/Account/Login")));
            metrics.Account("register-existing");
        }
        await tx.CommitAsync(ct);
        return null;
    }

    public async Task ResendVerificationAsync(string? email, CancellationToken ct = default)
    {
        var clean = InputRules.NormalizeEmail(email);
        if (clean is null) return;
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var account = await FindByEmailAsync(c, InputRules.EmailKey(clean), tx);
        if (account is { EmailVerifiedAt: null, IsDisabled: false })
            await IssueTokenIfCooledDownAsync(c, tx, account, PurposeVerify, VerifyLifetime, "account-verify", "/Account/Verify");
        await tx.CommitAsync(ct);
    }

    public async Task RequestPasswordResetAsync(string? email, CancellationToken ct = default)
    {
        var clean = InputRules.NormalizeEmail(email);
        if (clean is null) return;
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var account = await FindByEmailAsync(c, InputRules.EmailKey(clean), tx);
        if (account is { IsDisabled: false })
            await IssueTokenIfCooledDownAsync(c, tx, account, PurposeReset, ResetLifetime, "password-reset", "/Account/Reset");
        await tx.CommitAsync(ct);
        metrics.Account("reset-requested");
    }

    /// <summary>
    /// Consumes a verify token. The account is null if the token is unknown, used or expired. When two sign-ups used
    /// different passwords, the account stays unconfirmed until the person sets one through the returned reset token.
    /// </summary>
    public async Task<VerifyResult> VerifyEmailAsync(string? token, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var id = await ConsumeTokenAsync(c, tx, token, PurposeVerify, ct);
        if (id is null) { metrics.Account("verify-failed"); return new VerifyResult(null); }
        // One statement decides: a second sign-up arriving now either marks the account first or finds it confirmed.
        await c.ExecuteAsync("UPDATE dbo.Accounts SET EmailVerifiedAt = SYSUTCDATETIME() WHERE AccountID = @id AND EmailVerifiedAt IS NULL AND PasswordContested = 0", new { id }, tx);
        var account = await c.QuerySingleAsync<Account>("SELECT " + Columns + " FROM dbo.Accounts WHERE AccountID = @id", new { id }, tx);
        var resetToken = account.EmailVerifiedAt is null ? await CreateTokenAsync(c, tx, account.AccountID, PurposeReset, ResetLifetime) : null;
        await tx.CommitAsync(ct);
        metrics.Account(resetToken is null ? "verified" : "verified-choose-password");
        return new VerifyResult(account, resetToken);
    }

    /// <summary>True if the reset token is currently valid (does not consume it).</summary>
    public async Task<bool> ResetTokenValidAsync(string? token, CancellationToken ct = default)
    {
        if (HashToken(token) is not { } hash) return false;
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.AccountTokens WHERE TokenHash = @hash AND Purpose = @p AND UsedAt IS NULL AND ExpiresAt > SYSUTCDATETIME()",
            new { hash, p = PurposeReset }) == 1;
    }

    /// <summary>Sets a new password from a reset token. Signs out every session (new stamp), clears lockout, verifies the e-mail.</summary>
    public async Task<string?> ResetPasswordAsync(string? token, string? password, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var hash = HashToken(token);
        var account = hash is null ? null : await c.QuerySingleOrDefaultAsync<Account>(
            "SELECT " + Columns.Replace("AccountID", "a.AccountID", StringComparison.Ordinal) +
            " FROM dbo.Accounts a JOIN dbo.AccountTokens t ON t.AccountID = a.AccountID WHERE t.TokenHash = @hash AND t.Purpose = @p AND t.UsedAt IS NULL AND t.ExpiresAt > SYSUTCDATETIME()",
            new { hash, p = PurposeReset }, tx);
        if (account is null) return "Error.Token.Invalid";
        if (ValidatePassword(password, account.Email) is { } error) return error;
        if (await ConsumeTokenAsync(c, tx, token, PurposeReset, ct) is null) return "Error.Token.Invalid";
        await c.ExecuteAsync("""
            UPDATE dbo.Accounts SET PasswordHash = @h, SecurityStamp = NEWID(), FailedAccessCount = 0, LockoutEndUtc = NULL,
                   EmailVerifiedAt = COALESCE(EmailVerifiedAt, SYSUTCDATETIME()), PasswordContested = 0
             WHERE AccountID = @id;
            UPDATE dbo.AccountTokens SET UsedAt = SYSUTCDATETIME() WHERE AccountID = @id AND UsedAt IS NULL;
            """, new { h = Hasher.HashPassword(account, password!), id = account.AccountID }, tx);
        await tx.CommitAsync(ct);
        metrics.Account("reset-completed");
        return null;
    }

    public async Task<AccountLoginResult> PasswordSignInAsync(string? email, string? password, CancellationToken ct = default)
    {
        var clean = InputRules.NormalizeEmail(email);
        await using var c = await db.OpenAsync(ct);
        var account = clean is null ? null : await FindByEmailAsync(c, InputRules.EmailKey(clean));

        if (account is null || account.IsDisabled || string.IsNullOrEmpty(password) || password.Length > AdminUserService.MaxPasswordLength)
        {
            Hasher.VerifyHashedPassword(Dummy, Dummy.PasswordHash, password ?? "");
            metrics.Login("member-failed");
            return new AccountLoginResult(AccountLoginOutcome.Failed);
        }
        if (account.LockoutEndUtc > DateTime.UtcNow)
        {
            Hasher.VerifyHashedPassword(Dummy, Dummy.PasswordHash, password);
            metrics.Login("member-locked");
            return new AccountLoginResult(AccountLoginOutcome.Failed);
        }
        var verification = Hasher.VerifyHashedPassword(account, account.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            await RegisterFailureAsync(c, account.AccountID);
            metrics.Login("member-failed");
            return new AccountLoginResult(AccountLoginOutcome.Failed);
        }
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            await c.ExecuteAsync("UPDATE dbo.Accounts SET PasswordHash = @h WHERE AccountID = @id", new { h = Hasher.HashPassword(account, password), id = account.AccountID });

        // Only after the password is proven do we reveal "not verified yet" (the owner of the password may know it).
        if (account.EmailVerifiedAt is null)
        {
            metrics.Login("member-unverified");
            return new AccountLoginResult(AccountLoginOutcome.Unverified, account);
        }
        if (account.TwoFactorEnabled)
        {
            metrics.Login("member-2fa-required");
            return new AccountLoginResult(AccountLoginOutcome.RequiresTwoFactor, account);
        }
        await RegisterSuccessAsync(c, account.AccountID);
        metrics.Login("member-success");
        return new AccountLoginResult(AccountLoginOutcome.Success, account);
    }

    public async Task<bool> VerifyTwoFactorAsync(int accountId, string? code, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        var account = await c.QuerySingleOrDefaultAsync<Account>("SELECT " + Columns + " FROM dbo.Accounts WHERE AccountID = @accountId", new { accountId });
        if (account is null || account.IsDisabled || !account.TwoFactorEnabled || account.TotpSecretProtected is null) return false;
        if (account.LockoutEndUtc > DateTime.UtcNow) return false;
        var secret = TotpProtector.Unprotect(Convert.FromBase64String(account.TotpSecretProtected));
        var step = Totp.Verify(secret, code, DateTimeOffset.UtcNow);
        var accepted = step is not null && await c.ExecuteAsync(
            "UPDATE dbo.Accounts SET LastTotpStep = @step WHERE AccountID = @accountId AND (LastTotpStep IS NULL OR LastTotpStep < @step)",
            new { step, accountId }) == 1;
        if (!accepted)
        {
            await RegisterFailureAsync(c, accountId);
            metrics.Login("member-2fa-failed");
            return false;
        }
        await RegisterSuccessAsync(c, accountId);
        metrics.Login("member-success");
        return true;
    }

    public async Task<bool> EnableTwoFactorAsync(int accountId, byte[] secret, string? code, CancellationToken ct = default)
    {
        var step = Totp.Verify(secret, code, DateTimeOffset.UtcNow);
        if (step is null) return false;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync(
            "UPDATE dbo.Accounts SET TwoFactorEnabled = 1, TotpSecretProtected = @s, LastTotpStep = @step, SecurityStamp = NEWID() WHERE AccountID = @accountId",
            new { s = Convert.ToBase64String(TotpProtector.Protect(secret)), step, accountId });
        return true;
    }

    public async Task DisableTwoFactorAsync(int accountId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("UPDATE dbo.Accounts SET TwoFactorEnabled = 0, TotpSecretProtected = NULL, LastTotpStep = NULL, SecurityStamp = NEWID() WHERE AccountID = @accountId", new { accountId });
    }

    public bool CheckPassword(Account account, string? password) =>
        !string.IsNullOrEmpty(password) && password.Length <= AdminUserService.MaxPasswordLength &&
        Hasher.VerifyHashedPassword(account, account.PasswordHash, password) != PasswordVerificationResult.Failed;

    public async Task<string?> ChangePasswordAsync(int accountId, string? current, string? next, CancellationToken ct = default)
    {
        var account = await FindAsync(accountId, ct);
        if (account is null) return "Error.Generic";
        if (!CheckPassword(account, current)) return "Error.Password.CurrentWrong";
        if (ValidatePassword(next, account.Email) is { } error) return error;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("UPDATE dbo.Accounts SET PasswordHash = @h, SecurityStamp = NEWID() WHERE AccountID = @accountId",
            new { h = Hasher.HashPassword(account, next!), accountId });
        return null;
    }

    public async Task<string?> UpdateProfileAsync(int accountId, string? displayName, CancellationToken ct = default)
    {
        if (ValidateDisplayName(displayName) is { } error) return error;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("UPDATE dbo.Accounts SET DisplayName = @n WHERE AccountID = @accountId", new { n = InputRules.NormalizeName(displayName), accountId });
        return null;
    }

    /// <summary>Deletes the account and, by cascade, every survey, version, response and answer it owns.</summary>
    public async Task<bool> DeleteAsync(int accountId, string? password, CancellationToken ct = default)
    {
        var account = await FindAsync(accountId, ct);
        if (account is null || !CheckPassword(account, password)) return false;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.Accounts WHERE AccountID = @accountId", new { accountId }, commandTimeout: 120, cancellationToken: ct));
        metrics.Account("deleted");
        logger.LogInformation("Account {AccountId} deleted by its owner", accountId);
        return true;
    }

    // ---------- tokens ----------

    public static byte[]? HashToken(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100) return null;
        return SHA256.HashData(Encoding.ASCII.GetBytes(token));
    }

    private async Task IssueTokenIfCooledDownAsync(SqlConnection c, SqlTransaction tx, Account account, string purpose, TimeSpan lifetime, string messageType, string path)
    {
        // Serialise on the account row so two parallel resends can't both pass the cooldown check.
        await c.ExecuteAsync("SELECT 1 FROM dbo.Accounts WITH (UPDLOCK, ROWLOCK) WHERE AccountID = @id", new { id = account.AccountID }, tx);
        var last = await c.ExecuteScalarAsync<DateTime?>(
            "SELECT MAX(CreatedAt) FROM dbo.AccountTokens WHERE AccountID = @id AND Purpose = @purpose", new { id = account.AccountID, purpose }, tx);
        if (last is not null && DateTime.UtcNow - DateTime.SpecifyKind(last.Value, DateTimeKind.Utc) < ResendCooldown)
        {
            metrics.Account("cooldown");
            return;
        }
        await IssueTokenAsync(c, tx, account.AccountID, purpose, lifetime, messageType, account.Email,
            account.EmailVerifiedAt is null ? "" : account.DisplayName, account.Culture, path);
    }

    /// <param name="name">Empty until the address is confirmed: a stranger's text must not travel in mail to someone else.</param>
    private async Task IssueTokenAsync(SqlConnection c, SqlTransaction tx, int accountId, string purpose, TimeSpan lifetime, string messageType,
                                       string email, string name, string culture, string path)
    {
        var token = await CreateTokenAsync(c, tx, accountId, purpose, lifetime);
        var link = $"{path}?token={token}";
        await EnqueueAsync(c, tx, messageType, $"{messageType}:{Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)))[..32]}",
            new AccountEmail(email, name, culture, LinkProtector.Protect(link)));
    }

    private static async Task<string> CreateTokenAsync(SqlConnection c, SqlTransaction tx, int accountId, string purpose, TimeSpan lifetime)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        await c.ExecuteAsync(
            "INSERT INTO dbo.AccountTokens (TokenHash, AccountID, Purpose, ExpiresAt) VALUES (@hash, @accountId, @purpose, DATEADD(SECOND, @seconds, SYSUTCDATETIME()))",
            new { hash = HashToken(token), accountId, purpose, seconds = (int)lifetime.TotalSeconds }, tx);
        return token;
    }

    private static Task EnqueueAsync(SqlConnection c, SqlTransaction tx, string type, string dedup, AccountEmail payload) =>
        c.ExecuteAsync("""
            INSERT INTO dbo.OutboxMessages (MessageType, Payload, DedupKey)
            SELECT @type, @payload, @dedup WHERE NOT EXISTS (SELECT 1 FROM dbo.OutboxMessages WHERE DedupKey = @dedup)
            """, new { type, payload = JsonSerializer.Serialize(payload), dedup = Db.Key(dedup) }, tx);

    private static async Task<int?> ConsumeTokenAsync(SqlConnection c, SqlTransaction? tx, string? token, string purpose, CancellationToken ct)
    {
        if (HashToken(token) is not { } hash) return null;
        // Atomic single use: only one caller can flip UsedAt from NULL.
        return await c.ExecuteScalarAsync<int?>(new CommandDefinition("""
            UPDATE dbo.AccountTokens SET UsedAt = SYSUTCDATETIME()
            OUTPUT INSERTED.AccountID
            WHERE TokenHash = @hash AND Purpose = @purpose AND UsedAt IS NULL AND ExpiresAt > SYSUTCDATETIME()
            """, new { hash, purpose }, tx, cancellationToken: ct));
    }

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task RegisterFailureAsync(SqlConnection c, int accountId) =>
        await c.ExecuteAsync("""
            UPDATE dbo.Accounts
               SET FailedAccessCount = f.Failures,
                   LockoutEndUtc = CASE WHEN f.Failures >= @max THEN DATEADD(MINUTE, @minutes, SYSUTCDATETIME()) END
              FROM dbo.Accounts
             -- An expired lockout starts a new count; otherwise one wrong try per period would keep an account locked for ever.
             CROSS APPLY (SELECT CASE WHEN LockoutEndUtc <= SYSUTCDATETIME() THEN 1 ELSE FailedAccessCount + 1 END AS Failures) f
             WHERE AccountID = @accountId
            """, new { accountId, max = security.Value.MaxFailedLogins, minutes = security.Value.LockoutMinutes });

    private static Task RegisterSuccessAsync(SqlConnection c, int accountId) =>
        c.ExecuteAsync("UPDATE dbo.Accounts SET FailedAccessCount = 0, LockoutEndUtc = NULL, LastLoginAt = SYSUTCDATETIME() WHERE AccountID = @accountId", new { accountId });

    public string PublicUrl(string pathAndQuery) => survey.Value.PublicBaseUrl.TrimEnd('/') + pathAndQuery;
}
