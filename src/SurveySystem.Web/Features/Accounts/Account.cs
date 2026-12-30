using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Features.Survey;

namespace SurveySystem.Web.Features.Accounts;

/// <param name="PasswordContested">Somebody signed up again with another password before the address was confirmed.</param>
public sealed record Account(int AccountID, string Email, string DisplayName, string PasswordHash, Guid SecurityStamp, DateTime? EmailVerifiedAt,
                             bool TwoFactorEnabled, string? TotpSecretProtected, long? LastTotpStep, int FailedAccessCount, DateTime? LockoutEndUtc,
                             bool IsDisabled, string Culture, bool PasswordContested)
{
    /// <summary>Columns in the order of the record, prefixed for joins: <c>FROM dbo.Accounts a</c>.</summary>
    public const string Columns = "a.AccountID, a.Email, a.DisplayName, a.PasswordHash, a.SecurityStamp, a.EmailVerifiedAt, a.TwoFactorEnabled, " +
                                  "a.TotpSecretProtected, a.LastTotpStep, a.FailedAccessCount, a.LockoutEndUtc, a.IsDisabled, a.Culture, a.PasswordContested";

    public static Task<Account?> ByIdAsync(SqlConnection c, int id, SqlTransaction? tx = null) =>
        c.QuerySingleOrDefaultAsync<Account>("SELECT " + Columns + " FROM dbo.Accounts a WHERE a.AccountID = @id", new { id }, tx);

    /// <param name="email">An address from <see cref="InputRules.NormalizeEmail"/>.</param>
    public static Task<Account?> ByEmailAsync(SqlConnection c, string email, SqlTransaction? tx = null) =>
        c.QuerySingleOrDefaultAsync<Account>("SELECT " + Columns + " FROM dbo.Accounts a WHERE a.EmailNormalized = @key",
            new { key = InputRules.EmailKey(email) }, tx);
}

/// <summary>Rules and hashing for member passwords, in one place for sign-up, sign-in, reset and settings.</summary>
public static class AccountPassword
{
    private static readonly PasswordHasher<Account> Hasher = new();
    private static readonly string UnknownHash = Hasher.HashPassword(null!, "dummy-password-for-timing");

    public static string? Validate(string? password, string email)
    {
        if (string.IsNullOrEmpty(password) || password.Length < AdminUserService.MinPasswordLength) return "Error.Password.TooShort";
        if (password.Length > AdminUserService.MaxPasswordLength) return "Error.Password.TooLong";
        var local = email.Split('@')[0];
        if (local.Length >= 3 && password.Contains(local, StringComparison.OrdinalIgnoreCase)) return "Error.Password.ContainsEmail";
        return null;
    }

    public static string Hash(string password) => Hasher.HashPassword(null!, password);

    public static PasswordVerificationResult Verify(Account account, string password) =>
        Hasher.VerifyHashedPassword(account, account.PasswordHash, password);

    /// <summary>The same work as a real check, so the response time does not tell whether an address has an account.</summary>
    public static void PretendToVerify(string? password) => Hasher.VerifyHashedPassword(null!, UnknownHash, password ?? "");
}
