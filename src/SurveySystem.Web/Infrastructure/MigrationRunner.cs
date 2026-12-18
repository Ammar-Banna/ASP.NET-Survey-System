using System.Reflection;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace SurveySystem.Web.Infrastructure;

/// <summary>
/// Applies embedded Data/Migrations/*.sql scripts in order, once each.
/// Guarded by sp_getapplock so several instances starting together never race.
/// </summary>
public sealed partial class MigrationRunner(Db db, ILogger<MigrationRunner> logger)
{
    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BatchSeparator();

    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);

        var lockResult = await connection.ExecuteScalarAsync<int>(
            "DECLARE @r INT; EXEC @r = sp_getapplock @Resource='schema-migrations', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=60000; SELECT @r;",
            transaction: tx);
        if (lockResult < 0) throw new InvalidOperationException($"Could not acquire migration lock ({lockResult}).");

        await connection.ExecuteAsync(
            "IF OBJECT_ID('dbo.SchemaVersions') IS NULL CREATE TABLE dbo.SchemaVersions (ScriptName NVARCHAR(200) NOT NULL PRIMARY KEY, AppliedAt DATETIME2(0) NOT NULL DEFAULT SYSUTCDATETIME());",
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
