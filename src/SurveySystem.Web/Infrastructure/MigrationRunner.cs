using System.Reflection;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace SurveySystem.Web.Infrastructure;

/// <summary>
/// Applies embedded Data/Migrations/*.sql scripts in order, once each.
/// Guarded by sp_getapplock so several instances starting together never race.
/// </summary>
public sealed partial class MigrationRunner(Db db, IConfiguration configuration, ILogger<MigrationRunner> logger)
{
    /// <summary>
    /// A fresh server has no application database yet (error 4060). Create it from master when allowed.
    /// Production can turn this off (Database:CreateIfMissing=false) and pre-provision the database with a least-privilege login.
    /// </summary>
    private async Task EnsureDatabaseAsync(CancellationToken ct)
    {
        var builder = new SqlConnectionStringBuilder(db.ConnectionString);
        var name = builder.InitialCatalog;
        if (string.IsNullOrEmpty(name) || !configuration.GetValue("Database:CreateIfMissing", true)) return;
        builder.InitialCatalog = "master";
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync(ct);
        try
        {
            await master.ExecuteAsync(new CommandDefinition(
                "IF DB_ID(@name) IS NULL BEGIN DECLARE @sql NVARCHAR(300) = N'CREATE DATABASE ' + QUOTENAME(@name); EXEC (@sql); END",
                new { name }, commandTimeout: 120, cancellationToken: ct));
        }
        catch (SqlException ex) when (ex.Number == 1801) { /* another instance created it first */ }
        logger.LogInformation("Database {Database} is present", name);
    }

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BatchSeparator();

    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await EnsureDatabaseAsync(ct);
        await using var connection = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        var lockResult = await connection.ExecuteScalarAsync<int>(
            """
            DECLARE @r INT;
            EXEC @r = sp_getapplock @Resource='schema-migrations', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=60000;
            SELECT @r;
            """,
            transaction: tx);
        if (lockResult < 0) throw new InvalidOperationException($"Could not acquire migration lock ({lockResult}).");

        await connection.ExecuteAsync(
            """
            IF OBJECT_ID('dbo.SchemaVersions') IS NULL
              CREATE TABLE dbo.SchemaVersions (ScriptName NVARCHAR(200) NOT NULL PRIMARY KEY, AppliedAt DATETIME2(0) NOT NULL DEFAULT SYSUTCDATETIME());
            """,
            transaction: tx);
        var applied = (await connection.QueryAsync<string>("SELECT ScriptName FROM dbo.SchemaVersions", transaction: tx)).ToHashSet();

        var assembly = Assembly.GetExecutingAssembly();
        var scripts = assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Data.Migrations.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        foreach (var resource in scripts)
        {
            var name = resource[(resource.IndexOf(".Data.Migrations.", StringComparison.Ordinal) + ".Data.Migrations.".Length)..];
            if (applied.Contains(name)) continue;

            await using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(ct);
            foreach (var batch in BatchSeparator().Split(sql).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                await connection.ExecuteAsync(new CommandDefinition(batch, transaction: tx, commandTimeout: 120, cancellationToken: ct));
            }
            await connection.ExecuteAsync("INSERT INTO dbo.SchemaVersions (ScriptName) VALUES (@name)", new { name }, tx);
            logger.LogInformation("Applied migration {Migration}", name);
        }

        await tx.CommitAsync(ct);
    }
}
