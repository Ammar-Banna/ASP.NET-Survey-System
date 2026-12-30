using Dapper;
using Microsoft.Data.SqlClient;

namespace SurveySystem.Web.Infrastructure;

/// <summary>Creates pooled connections. Every caller disposes its own connection (no shared state).</summary>
public sealed class Db(IConfiguration configuration)
{
    private readonly string _connectionString = configuration.GetConnectionString("Survey")
        ?? throw new InvalidOperationException("Connection string 'ConnectionStrings:Survey' is not configured.");

    public string ConnectionString => _connectionString;

    /// <summary>
    /// A parameter for a VARCHAR key column such as OutboxMessages.DedupKey. Dapper sends strings as NVARCHAR, which makes
    /// SQL Server convert the column and scan the table instead of seeking the index; the scan then waits on rows other
    /// requests are still inserting.
    /// </summary>
    public static DbString Key(string value) => new() { Value = value, IsAnsi = true, Length = 100 };

    private static readonly string[] UniqueIndexes =
    [
        "UX_SurveyResponses_EmailNormalized", "UX_SurveyResponses_SubmissionToken", "UX_AdminUsers_NormalizedUserName", "UX_Outbox_DedupKey",
        "UX_Accounts_EmailNormalized", "UX_FormResponses_Token", "UX_FormResponses_Dedup", "UX_Surveys_PublicId",
    ];

    public async Task<SqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    public static bool IsUniqueViolation(SqlException ex, out string? indexName)
    {
        indexName = null;
        if (ex.Number is not (2601 or 2627)) return false;
        indexName = UniqueIndexes.FirstOrDefault(name => ex.Message.Contains(name, StringComparison.Ordinal));
        return true;
    }
}
