using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Survey;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Accounts;

public enum AccountLoginOutcome { Success, RequiresTwoFactor, Unverified, Failed }

public sealed record AccountLoginResult(AccountLoginOutcome Outcome, Account? Account = null);

/// <summary>
/// Signing in and the settings of a member account. Same primitives as admin accounts: PBKDF2 hasher, atomic lockout in
/// the database, constant work for unknown e-mails, TOTP with replay protection. Sign-up, confirmation and reset are in
/// <see cref="AccountRegistration"/>.
/// </summary>
public sealed class AccountService(Db db, IDataProtectionProvider dataProtection, IOptions<SecurityOptions> security,
                                   AppMetrics metrics, ILogger<AccountService> logger)
{
    private IDataProtector TotpProtector => dataProtection.CreateProtector("SurveySystem.Account.TotpSecret.v1");

    public async Task<Account?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await Account.ByIdAsync(c, id);
    }

    // ---------- signing in ----------

    public async Task<AccountLoginResult> PasswordSignInAsync(string? email, string? password, CancellationToken ct = default)
    {
        var clean = InputRules.NormalizeEmail(email);
        await using var c = await db.OpenAsync(ct);
        var account = clean is null ? null : await Account.ByEmailAsync(c, clean);

        if (account is null || account.IsDisabled || string.IsNullOrEmpty(password) || password.Length > AdminUserService.MaxPasswordLength)
        {
            AccountPassword.PretendToVerify(password);
            metrics.Login("member-failed");
            return new AccountLoginResult(AccountLoginOutcome.Failed);
        }
        if (account.LockoutEndUtc > DateTime.UtcNow)
        {
            AccountPassword.PretendToVerify(password);
            metrics.Login("member-locked");
            return new AccountLoginResult(AccountLoginOutcome.Failed);
        }
        var verification = AccountPassword.Verify(account, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            await RegisterFailureAsync(c, account.AccountID);
            metrics.Login("member-failed");
            return new AccountLoginResult(AccountLoginOutcome.Failed);
        }
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            await c.ExecuteAsync("UPDATE dbo.Accounts SET PasswordHash = @hash WHERE AccountID = @id",
                new { hash = AccountPassword.Hash(password), id = account.AccountID });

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
        var account = await Account.ByIdAsync(c, accountId);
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
        await c.ExecuteAsync("""
            UPDATE dbo.Accounts SET TwoFactorEnabled = 0, TotpSecretProtected = NULL, LastTotpStep = NULL, SecurityStamp = NEWID()
             WHERE AccountID = @accountId
            """, new { accountId });
    }

    // ---------- settings ----------

    public static string? ValidateDisplayName(string? name) =>
        InputRules.NormalizeName(name) is { } n && n.Length <= 80 ? null : "Error.DisplayName.Invalid";

    public bool CheckPassword(Account account, string? password) =>
        !string.IsNullOrEmpty(password) && password.Length <= AdminUserService.MaxPasswordLength &&
        AccountPassword.Verify(account, password) != PasswordVerificationResult.Failed;

    public async Task<string?> ChangePasswordAsync(int accountId, string? current, string? next, CancellationToken ct = default)
    {
        var account = await FindAsync(accountId, ct);
        if (account is null) return "Error.Generic";
        if (!CheckPassword(account, current)) return "Error.Password.CurrentWrong";
        if (AccountPassword.Validate(next, account.Email) is { } error) return error;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("UPDATE dbo.Accounts SET PasswordHash = @hash, SecurityStamp = NEWID() WHERE AccountID = @accountId",
            new { hash = AccountPassword.Hash(next!), accountId });
        return null;
    }

    public async Task<string?> UpdateProfileAsync(int accountId, string? displayName, CancellationToken ct = default)
    {
        if (ValidateDisplayName(displayName) is { } error) return error;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("UPDATE dbo.Accounts SET DisplayName = @name WHERE AccountID = @accountId",
            new { name = InputRules.NormalizeName(displayName), accountId });
        return null;
    }

    /// <summary>Deletes the account and, by cascade, every survey, version, response and answer it owns.</summary>
    public async Task<bool> DeleteAsync(int accountId, string? password, CancellationToken ct = default)
    {
        var account = await FindAsync(accountId, ct);
        if (account is null || !CheckPassword(account, password)) return false;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync(new CommandDefinition("DELETE FROM dbo.Accounts WHERE AccountID = @accountId", new { accountId },
            commandTimeout: 120, cancellationToken: ct));
        metrics.Account("deleted");
        logger.LogInformation("Account {AccountId} deleted by its owner", accountId);
        return true;
    }

    // ---------- lockout ----------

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
        c.ExecuteAsync("""
            UPDATE dbo.Accounts SET FailedAccessCount = 0, LockoutEndUtc = NULL, LastLoginAt = SYSUTCDATETIME()
             WHERE AccountID = @accountId
            """, new { accountId });
}
