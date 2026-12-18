using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace SurveySystem.Tests.Infrastructure;

/// <summary>
/// A real SQL Server for integration tests. Uses TEST_SQL_SERVER (a server-level connection string)
/// when set, otherwise starts a disposable SQL Server 2022 container via Testcontainers.
/// Each test factory gets its own fresh database.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private MsSqlContainer? _container;
    public string ServerConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("TEST_SQL_SERVER");
        if (!string.IsNullOrWhiteSpace(external))
        {
            ServerConnectionString = external;
            return;
        }
        _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await _container.StartAsync();
        ServerConnectionString = _container.GetConnectionString();
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = "SurveyTest_" + Guid.NewGuid().ToString("N")[..12];
        await using var c = new SqlConnection(ServerConnectionString);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE [{name}]";
        await cmd.ExecuteNonQueryAsync();
        return new SqlConnectionStringBuilder(ServerConnectionString) { InitialCatalog = name, TrustServerCertificate = true }.ConnectionString;
    }

    public async Task DropDatabaseAsync(string connectionString)
    {
        var name = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        SqlConnection.ClearAllPools();
        await using var c = new SqlConnection(ServerConnectionString);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];";
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }
}

[CollectionDefinition("sql")]
public sealed class SqlCollection : ICollectionFixture<SqlServerFixture>;
