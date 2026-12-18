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
