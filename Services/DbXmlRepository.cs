using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.SqlClient;

namespace NileShop.Services;

/// <summary>
/// Stores the DataProtection key ring (what decrypts login cookies) in SQL Server so it survives a Publish
/// that replaces the app folder. If the DataProtectionKeys table does not exist yet, it falls back to the
/// folder repository, so nothing breaks before the SQL script has been run.
/// </summary>
public sealed class DbXmlRepository(string connectionString, IXmlRepository fallback, ILogger<DbXmlRepository> logger) : IXmlRepository
{
    private readonly object gate = new();
    private bool? useDatabase;

    private bool UseDatabase()
    {
        lock (gate)
        {
            if (useDatabase.HasValue) return useDatabase.Value;
            try
            {
                using var conn = new SqlConnection(connectionString);
                conn.Open();
                using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.DataProtectionKeys', N'U') IS NULL THEN 0 ELSE 1 END", conn);
                useDatabase = Convert.ToInt32(cmd.ExecuteScalar()) == 1;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "DataProtection key table check failed; using the folder key store.");
                useDatabase = false;
            }
            logger.LogInformation("DataProtection keys stored in {Store}.", useDatabase.Value ? "database" : "folder");
            return useDatabase.Value;
        }
    }

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        if (!UseDatabase()) return fallback.GetAllElements();
        var list = new List<XElement>();
        using var conn = new SqlConnection(connectionString);
        conn.Open();
        using var cmd = new SqlCommand("SELECT [Xml] FROM dbo.DataProtectionKeys ORDER BY [Id]", conn);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(XElement.Parse(reader.GetString(0)));
        return list;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        if (!UseDatabase()) { fallback.StoreElement(element, friendlyName); return; }
        using var conn = new SqlConnection(connectionString);
        conn.Open();
        using var cmd = new SqlCommand("INSERT INTO dbo.DataProtectionKeys ([FriendlyName],[Xml]) VALUES (@n,@x)", conn);
        cmd.Parameters.AddWithValue("@n", friendlyName ?? "");
        cmd.Parameters.AddWithValue("@x", element.ToString(SaveOptions.DisableFormatting));
        cmd.ExecuteNonQuery();
    }
}
