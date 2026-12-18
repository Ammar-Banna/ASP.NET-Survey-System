using System.Xml.Linq;
using Dapper;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.SqlClient;

namespace SurveySystem.Web.Infrastructure;

/// <summary>Shared Data Protection key ring in SQL Server, so any instance can read cookies issued by another.</summary>
public sealed class SqlXmlRepository(string connectionString) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = new SqlConnection(connectionString);
        return connection.Query<string>("SELECT Xml FROM dbo.DataProtectionKeys ORDER BY KeyID")
            .Select(x => XElement.Parse(x)).ToList();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var connection = new SqlConnection(connectionString);
        connection.Execute("INSERT INTO dbo.DataProtectionKeys (FriendlyName, Xml) VALUES (@friendlyName, @xml)",
            new { friendlyName, xml = element.ToString(SaveOptions.DisableFormatting) });
    }
}

public static class SharedKeyRing
{
    /// <summary>
    /// Creates the first Data Protection key exactly once across all instances. Without this, instances that boot
    /// together on an empty key table each create their own key, and cookies/antiforgery tokens issued by one are
    /// rejected by the other until the 24 h key-ring refresh (seen in CI as 2 % failed submits behind the LB).
    /// Later rotations are safe: Data Protection creates the next key days before it is needed.
    /// </summary>
    public static async Task EnsureAsync(IServiceProvider services, string connectionString, CancellationToken ct = default)
    {
        await using var c = new SqlConnection(connectionString);
        await c.OpenAsync(ct);
        var got = await c.ExecuteScalarAsync<int>(
            "DECLARE @r INT; EXEC @r = sp_getapplock @Resource='dp-keyring', @LockMode='Exclusive', @LockOwner='Session', @LockTimeout=60000; SELECT @r;");
        if (got < 0) throw new InvalidOperationException($"Could not acquire key-ring lock ({got}).");
        try
        {
            var keys = services.GetRequiredService<Microsoft.AspNetCore.DataProtection.KeyManagement.IKeyManager>();
            var now = DateTimeOffset.UtcNow;
            if (!keys.GetAllKeys().Any(k => !k.IsRevoked && k.ActivationDate <= now && k.ExpirationDate > now.AddDays(2)))
                keys.CreateNewKey(now, now.AddDays(90));
        }
        finally
        {
            await c.ExecuteAsync("EXEC sp_releaseapplock @Resource='dp-keyring', @LockOwner='Session';");
        }
    }
}
