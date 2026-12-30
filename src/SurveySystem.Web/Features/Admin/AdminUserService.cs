using System.Text;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Web.Features.Admin;

public sealed record AdminUser(int UserID, string UserName, string PasswordHash, Guid SecurityStamp, bool TwoFactorEnabled,
                               string? TotpSecretProtected, long? LastTotpStep, int FailedAccessCount, DateTime? LockoutEndUtc);

public enum LoginOutcome { Success, RequiresTwoFactor, Failed }

public sealed record LoginResult(LoginOutcome Outcome, AdminUser? User = null);

/// <summary>
/// Admin accounts: PBKDF2 (ASP.NET Core Identity hasher, 100k+ iterations, per-user salt),
/// DB-backed lockout shared by all instances (atomic increment, no check-then-set),
/// constant work for unknown users (no username enumeration by timing),
/// ASCII-only usernames (no Unicode look-alike/homoglyph accounts), TOTP with replay protection.
/// </summary>
public sealed class AdminUserService(Db db, IDataProtectionProvider dataProtection, IOptions<SecurityOptions> security,
                                     AppMetrics metrics, ILogger<AdminUserService> logger)
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 128;
    private static readonly PasswordHasher<AdminUser> Hasher = new();
    private static readonly AdminUser Dummy = new(0, "dummy", Hasher.HashPassword(null!, "dummy-password-for-timing"), Guid.Empty, false, null, null, 0, null);

    private const string Columns = "UserID, UserName, PasswordHash, SecurityStamp, TwoFactorEnabled, TotpSecretProtected, " +
                                   "LastTotpStep, FailedAccessCount, LockoutEndUtc";

    private IDataProtector TotpProtector => dataProtection.CreateProtector("SurveySystem.Admin.TotpSecret.v1");

    /// <summary>Usernames are 3–64 chars of [A-Za-z0-9._-]. Longer input is rejected, never truncated.</summary>
    public static string? NormalizeUserName(string? raw)
    {
        if (raw is null) return null;
        var s = raw.Trim().Normalize(NormalizationForm.FormKC);
        if (s.Length is < 3 or > 64) return null;
        foreach (var c in s)
            if (!(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-')) return null;
        return s.ToUpperInvariant();
    }

    public static string? ValidatePassword(string? password, string userName)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength) return "Error.Password.TooShort";
        if (password.Length > MaxPasswordLength) return "Error.Password.TooLong";
        if (password.Contains(userName, StringComparison.OrdinalIgnoreCase)) return "Error.Password.ContainsUser";
        return null;
    }

    public async Task<AdminUser?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<AdminUser>("SELECT " + Columns + " FROM dbo.AdminUsers WHERE UserID = @id", new { id });
    }

    private static async Task<AdminUser?> FindByNameAsync(SqlConnection c, string normalized) =>
        await c.QuerySingleOrDefaultAsync<AdminUser>("SELECT " + Columns + " FROM dbo.AdminUsers WHERE NormalizedUserName = @normalized", new { normalized });

    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.AdminUsers");
    }

    public async Task<string?> CreateAsync(string userName, string password, CancellationToken ct = default)
    {
        var normalized = NormalizeUserName(userName);
        if (normalized is null) return "Error.UserName.Invalid";
        var pwError = ValidatePassword(password, userName.Trim());
        if (pwError is not null) return pwError;
        await using var c = await db.OpenAsync(ct);
        try
        {
            await c.ExecuteAsync("INSERT INTO dbo.AdminUsers (UserName, NormalizedUserName, PasswordHash) VALUES (@u, @n, @h)",
                new { u = userName.Trim(), n = normalized, h = Hasher.HashPassword(null!, password) });
            return null;
        }
        catch (SqlException ex) when (Db.IsUniqueViolation(ex, out _))
        {
            return "Error.UserName.Taken";
        }
    }

    public async Task<LoginResult> PasswordSignInAsync(string? userName, string? password, CancellationToken ct = default)
    {
        var normalized = NormalizeUserName(userName);
        await using var c = await db.OpenAsync(ct);
        var user = normalized is null ? null : await FindByNameAsync(c, normalized);

        if (user is null || string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength)
        {
            Hasher.VerifyHashedPassword(Dummy, Dummy.PasswordHash, password ?? ""); // equalise timing
            metrics.Login("failed");
            return new LoginResult(LoginOutcome.Failed);
        }

        if (user.LockoutEndUtc > DateTime.UtcNow)
        {
            Hasher.VerifyHashedPassword(Dummy, Dummy.PasswordHash, password);
            metrics.Login("locked");
            logger.LogWarning("Login attempt for locked admin {UserId}", user.UserID);
            return new LoginResult(LoginOutcome.Failed);
        }

        var verification = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            await RegisterFailureAsync(c, user.UserID);
            metrics.Login("failed");
            return new LoginResult(LoginOutcome.Failed);
        }
        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
            await c.ExecuteAsync("UPDATE dbo.AdminUsers SET PasswordHash = @h WHERE UserID = @id",
                new { h = Hasher.HashPassword(user, password), id = user.UserID });

        if (user.TwoFactorEnabled)
        {
            metrics.Login("password-ok-2fa-required");
            return new LoginResult(LoginOutcome.RequiresTwoFactor, user);
        }

        await RegisterSuccessAsync(c, user.UserID);
        metrics.Login("success");
        return new LoginResult(LoginOutcome.Success, user);
    }

    /// <summary>Verifies a TOTP code; each time step can be used once (atomic compare-and-set on LastTotpStep).</summary>
    public async Task<bool> VerifyTwoFactorAsync(int userId, string? code, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        var user = await c.QuerySingleOrDefaultAsync<AdminUser>("SELECT " + Columns + " FROM dbo.AdminUsers WHERE UserID = @userId", new { userId });
        if (user is null || !user.TwoFactorEnabled || user.TotpSecretProtected is null) return false;
        if (user.LockoutEndUtc > DateTime.UtcNow) { metrics.Login("locked"); return false; }

        var secret = TotpProtector.Unprotect(Convert.FromBase64String(user.TotpSecretProtected));
        var step = Totp.Verify(secret, code, DateTimeOffset.UtcNow);
        var accepted = step is not null && await c.ExecuteAsync(
            "UPDATE dbo.AdminUsers SET LastTotpStep = @step WHERE UserID = @userId AND (LastTotpStep IS NULL OR LastTotpStep < @step)",
            new { step, userId }) == 1;

        if (!accepted)
        {
            await RegisterFailureAsync(c, userId);
            metrics.Login(step is null ? "2fa-failed" : "2fa-replay");
            return false;
        }
        await RegisterSuccessAsync(c, userId);
        metrics.Login("success");
        return true;
    }

    public async Task<bool> EnableTwoFactorAsync(int userId, byte[] secret, string? code, CancellationToken ct = default)
    {
        var step = Totp.Verify(secret, code, DateTimeOffset.UtcNow);
        if (step is null) return false;
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync(
            "UPDATE dbo.AdminUsers SET TwoFactorEnabled = 1, TotpSecretProtected = @s, LastTotpStep = @step, SecurityStamp = NEWID() WHERE UserID = @userId",
            new { s = Convert.ToBase64String(TotpProtector.Protect(secret)), step, userId });
        return true;
    }

    public async Task DisableTwoFactorAsync(int userId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("""
            UPDATE dbo.AdminUsers SET TwoFactorEnabled = 0, TotpSecretProtected = NULL, LastTotpStep = NULL, SecurityStamp = NEWID()
             WHERE UserID = @userId
            """, new { userId });
    }

    public async Task<string?> ChangePasswordAsync(int userId, string? current, string? next, CancellationToken ct = default)
    {
        var user = await FindAsync(userId, ct);
        if (user is null) return "Error.Generic";
        if (string.IsNullOrEmpty(current) || Hasher.VerifyHashedPassword(user, user.PasswordHash, current) == PasswordVerificationResult.Failed)
            return "Error.Password.CurrentWrong";
        var error = ValidatePassword(next, user.UserName);
        if (error is not null) return error;
        await using var c = await db.OpenAsync(ct);
        // New SecurityStamp signs out every other session of this user.
        await c.ExecuteAsync("UPDATE dbo.AdminUsers SET PasswordHash = @h, SecurityStamp = NEWID() WHERE UserID = @userId",
            new { h = Hasher.HashPassword(user, next!), userId });
        return null;
    }

    public bool CheckPassword(AdminUser user, string? password) =>
        !string.IsNullOrEmpty(password) && Hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    public async Task AdminResetAsync(string userName, bool unlock, bool resetTwoFactor, CancellationToken ct = default)
    {
        var normalized = NormalizeUserName(userName) ?? throw new ArgumentException("Invalid user name");
        await using var c = await db.OpenAsync(ct);
        var rows = await c.ExecuteAsync("""
            UPDATE dbo.AdminUsers SET
              FailedAccessCount = CASE WHEN @unlock = 1 THEN 0 ELSE FailedAccessCount END,
              LockoutEndUtc = CASE WHEN @unlock = 1 THEN NULL ELSE LockoutEndUtc END,
              TwoFactorEnabled = CASE WHEN @resetTwoFactor = 1 THEN 0 ELSE TwoFactorEnabled END,
              TotpSecretProtected = CASE WHEN @resetTwoFactor = 1 THEN NULL ELSE TotpSecretProtected END,
              SecurityStamp = NEWID()
            WHERE NormalizedUserName = @normalized
            """, new { normalized, unlock, resetTwoFactor });
        if (rows == 0) throw new InvalidOperationException("User not found");
    }

    private async Task RegisterFailureAsync(SqlConnection c, int userId)
    {
        await c.ExecuteAsync("""
            UPDATE dbo.AdminUsers
               SET FailedAccessCount = f.Failures,
                   LockoutEndUtc = CASE WHEN f.Failures >= @max THEN DATEADD(MINUTE, @minutes, SYSUTCDATETIME()) END
              FROM dbo.AdminUsers
             -- An expired lockout starts a new count; otherwise one wrong try per period would keep an account locked for ever.
             CROSS APPLY (SELECT CASE WHEN LockoutEndUtc <= SYSUTCDATETIME() THEN 1 ELSE FailedAccessCount + 1 END AS Failures) f
             WHERE UserID = @userId
            """, new { userId, max = security.Value.MaxFailedLogins, minutes = security.Value.LockoutMinutes });
    }

    private static Task RegisterSuccessAsync(SqlConnection c, int userId) =>
        c.ExecuteAsync("""
            UPDATE dbo.AdminUsers SET FailedAccessCount = 0, LockoutEndUtc = NULL, LastLoginAt = SYSUTCDATETIME()
             WHERE UserID = @userId
            """, new { userId });
}
