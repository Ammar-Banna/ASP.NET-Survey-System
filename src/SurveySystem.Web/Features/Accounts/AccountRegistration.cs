using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using SurveySystem.Web.Features.Notifications;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

/// <summary>Result of opening a confirmation link. <paramref name="ResetToken"/> is set when a password must be chosen first.</summary>
public sealed record VerifyResult(Account? Account, string? ResetToken = null);

/// <summary>
/// Everything that goes through a member's mailbox: sign-up, confirming the address, and resetting the password.
/// None of it reveals to the person at the keyboard whether an address has an account.
/// </summary>
public sealed class AccountRegistration(Db db, AccountTokens tokens, AppMetrics metrics)
{
    /// <summary>Returns a field → error-key map, or null when the request was accepted (whether or not the address was new).</summary>
    /// <param name="termsVersion">The terms the person accepted (with the minimum-age confirmation); null is refused.</param>
    public async Task<Dictionary<string, string>?> RegisterAsync(string? email, string? displayName, string? password, string culture,
                                                                 string? termsVersion, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(termsVersion)) errors["Terms"] = "Error.Terms";
        var cleanEmail = InputRules.NormalizeEmail(email);
        if (cleanEmail is null) errors["Email"] = string.IsNullOrWhiteSpace(email) ? "Error.Email.Required" : "Error.Email.Invalid";
        if (AccountService.ValidateDisplayName(displayName) is { } nameError) errors["DisplayName"] = nameError;
        if (AccountPassword.Validate(password, cleanEmail ?? "") is { } passwordError) errors["Password"] = passwordError;
        if (errors.Count > 0) return errors;

        var signUp = new SignUp(cleanEmail!, InputRules.NormalizeName(displayName)!, password!, culture, termsVersion!);
        // A parallel request may create the same address first: then this one is a repeated sign-up.
        while (!await TryRegisterAsync(signUp, ct)) metrics.Account("register-race");
        return null;
    }

    private sealed record SignUp(string Email, string Name, string Password, string Culture, string TermsVersion);

    /// <summary>False when the address appeared between looking and inserting.</summary>
    private async Task<bool> TryRegisterAsync(SignUp signUp, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var existing = await Account.ByEmailAsync(c, signUp.Email, tx);
        if (existing is null)
        {
            if (await InsertAsync(c, tx, signUp) is not int id) return false;
            await tokens.SendAsync(c, tx, LinkKind.Verify, id, signUp.Email, name: "", signUp.Culture);
            metrics.Account("registered");
        }
        else if (existing.EmailVerifiedAt is null)
        {
            // Same answer as a new address; re-send the link (within the cooldown nothing is sent).
            // A different password means a typo the first time, or two people: the mailbox owner decides when confirming.
            if (AccountPassword.Verify(existing, signUp.Password) == PasswordVerificationResult.Failed)
                await c.ExecuteAsync("UPDATE dbo.Accounts SET PasswordContested = 1, DisplayName = @Name, Culture = @Culture WHERE AccountID = @id",
                    new { signUp.Name, signUp.Culture, id = existing.AccountID }, tx);
            await tokens.SendAgainAsync(c, tx, existing, LinkKind.Verify);
            metrics.Account("register-unverified-again");
        }
        else
        {
            AccountPassword.PretendToVerify(signUp.Password); // the other branches hash too
            // Tell the real owner, not the requester: no enumeration, and the owner learns someone tried.
            await AccountTokens.EnqueueAsync(c, tx, MessageTypes.AccountExists,
                $"{MessageTypes.AccountExists}:{existing.AccountID}:{DateTime.UtcNow:yyyyMMddHH}",
                new AccountEmail(existing.Email, existing.DisplayName, existing.Culture, tokens.ProtectLink("/Account/Login")));
            metrics.Account("register-existing");
        }
        await tx.CommitAsync(ct);
        return true;
    }

    private static async Task<int?> InsertAsync(SqlConnection c, SqlTransaction tx, SignUp signUp)
    {
        try
        {
            return await c.ExecuteScalarAsync<int>("""
                INSERT INTO dbo.Accounts (Email, EmailNormalized, DisplayName, PasswordHash, Culture, TermsVersion, TermsAcceptedAt)
                OUTPUT INSERTED.AccountID VALUES (@Email, @key, @Name, @hash, @Culture, @TermsVersion, SYSUTCDATETIME())
                """, new
            {
                signUp.Email, key = InputRules.EmailKey(signUp.Email), signUp.Name,
                hash = AccountPassword.Hash(signUp.Password), signUp.Culture, signUp.TermsVersion,
            }, tx);
        }
        catch (SqlException ex) when (Db.IsUniqueViolation(ex, out _))
        {
            return null;
        }
    }

    public async Task ResendVerificationAsync(string? email, CancellationToken ct = default) =>
        await SendAgainIfAsync(email, account => account is { EmailVerifiedAt: null, IsDisabled: false }, LinkKind.Verify, ct);

    public async Task RequestPasswordResetAsync(string? email, CancellationToken ct = default)
    {
        if (await SendAgainIfAsync(email, account => !account.IsDisabled, LinkKind.Reset, ct)) metrics.Account("reset-requested");
    }

    /// <summary>False when the text is no address at all; otherwise true, whether or not an account was found.</summary>
    private async Task<bool> SendAgainIfAsync(string? email, Func<Account, bool> allowed, LinkKind kind, CancellationToken ct)
    {
        var clean = InputRules.NormalizeEmail(email);
        if (clean is null) return false;
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var account = await Account.ByEmailAsync(c, clean, tx);
        if (account is not null && allowed(account)) await tokens.SendAgainAsync(c, tx, account, kind);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Consumes a verify token. The account is null if the token is unknown, used or expired. When two sign-ups used
    /// different passwords, the account stays unconfirmed until the person sets one through the returned reset token.
    /// </summary>
    public async Task<VerifyResult> VerifyEmailAsync(string? token, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        if (await AccountTokens.ConsumeAsync(c, tx, token, LinkKind.Verify, ct) is not int id)
        {
            metrics.Account("verify-failed");
            return new VerifyResult(null);
        }
        // One statement decides: a second sign-up arriving now either marks the account first or finds it confirmed.
        await c.ExecuteAsync("""
            UPDATE dbo.Accounts SET EmailVerifiedAt = SYSUTCDATETIME()
             WHERE AccountID = @id AND EmailVerifiedAt IS NULL AND PasswordContested = 0
            """, new { id }, tx);
        var account = (await Account.ByIdAsync(c, id, tx))!;
        var resetToken = account.EmailVerifiedAt is null ? await AccountTokens.CreateAsync(c, tx, id, LinkKind.Reset) : null;
        await tx.CommitAsync(ct);
        metrics.Account(resetToken is null ? "verified" : "verified-choose-password");
        return new VerifyResult(account, resetToken);
    }

    /// <summary>True if the reset token is currently valid (does not consume it).</summary>
    public async Task<bool> ResetTokenValidAsync(string? token, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await FindByResetTokenAsync(c, null, token) is not null;
    }

    /// <summary>Sets a new password from a reset token. Signs out every session (new stamp), clears lockout, verifies the e-mail.</summary>
    public async Task<string?> ResetPasswordAsync(string? token, string? password, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await c.BeginTransactionAsync(ct);
        var account = await FindByResetTokenAsync(c, tx, token);
        if (account is null) return "Error.Token.Invalid";
        if (AccountPassword.Validate(password, account.Email) is { } error) return error;
        if (await AccountTokens.ConsumeAsync(c, tx, token, LinkKind.Reset, ct) is null) return "Error.Token.Invalid";
        await c.ExecuteAsync("""
            UPDATE dbo.Accounts SET PasswordHash = @hash, SecurityStamp = NEWID(), FailedAccessCount = 0, LockoutEndUtc = NULL,
                   EmailVerifiedAt = COALESCE(EmailVerifiedAt, SYSUTCDATETIME()), PasswordContested = 0
             WHERE AccountID = @id;
            UPDATE dbo.AccountTokens SET UsedAt = SYSUTCDATETIME() WHERE AccountID = @id AND UsedAt IS NULL;
            """, new { hash = AccountPassword.Hash(password!), id = account.AccountID }, tx);
        await tx.CommitAsync(ct);
        metrics.Account("reset-completed");
        return null;
    }

    private static async Task<Account?> FindByResetTokenAsync(SqlConnection c, SqlTransaction? tx, string? token) =>
        AccountTokens.Hash(token) is not { } hash ? null : await c.QuerySingleOrDefaultAsync<Account>(
            "SELECT " + Account.Columns + """
             FROM dbo.Accounts a JOIN dbo.AccountTokens t ON t.AccountID = a.AccountID
             WHERE t.TokenHash = @hash AND t.Purpose = @purpose AND t.UsedAt IS NULL AND t.ExpiresAt > SYSUTCDATETIME()
            """, new { hash, purpose = LinkKind.Reset.Purpose }, tx);
}
