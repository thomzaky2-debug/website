using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Data.SqlClient;

namespace NileShop.Services;

/// <summary>
/// Stores the DataProtection key ring (what decrypts login cookies) in SQL Server so it survives a Publish
/// that replaces the app folder. If the DataProtectionKeys table does not exist yet, it falls back to the
/// folder repository, so nothing breaks before the SQL script has been run.
/// </summary>
public sealed class DbXmlRepository(string connectionString, IXmlRepository fallback, ILogger<DbXmlRepository> logger, byte[]? keyOverride = null) : IXmlRepository
{
    private const string Prefix = "enc1:";
    private readonly byte[] encryptionKey = keyOverride ?? DeriveKey(connectionString);

    /// <summary>Key for encrypting the stored XML, derived from the database login in the connection string (never stored in the database).</summary>
    public static byte[] DeriveKey(string connectionString)
    {
        string secret;
        try
        {
            var b = new SqlConnectionStringBuilder(connectionString);
            secret = !string.IsNullOrEmpty(b.Password) ? b.UserID + "\n" + b.Password : connectionString;
        }
        catch { secret = connectionString; }
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), 32, salt: Encoding.UTF8.GetBytes("NileShop.DataProtection.Keys"), info: Encoding.UTF8.GetBytes("aes-gcm-v1"));
    }

    public static string Encrypt(string plain, byte[] key)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length]; var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, data, cipher, tag);
        return Prefix + Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    /// <summary>Returns null when the value is not ours or the key does not match (for example the database password changed).</summary>
    public static string? Decrypt(string stored, byte[] key)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            var raw = Convert.FromBase64String(stored[Prefix.Length..]);
            var plain = new byte[raw.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(raw.AsSpan(0, 12), raw.AsSpan(28), raw.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return null; }
    }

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
                logger.LogWarning(ex, "DataProtection key table check failed; using the folder key store for now and checking again on the next call.");
                return false;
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
        while (reader.Read())
        {
            var plain = Decrypt(reader.GetString(0), encryptionKey);
            if (plain is null) { logger.LogWarning("A stored DataProtection key could not be decrypted and was skipped."); continue; }
            list.Add(XElement.Parse(plain));
        }
        return list;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        if (!UseDatabase()) { fallback.StoreElement(element, friendlyName); return; }
        using var conn = new SqlConnection(connectionString);
        conn.Open();
        using var cmd = new SqlCommand("INSERT INTO dbo.DataProtectionKeys ([FriendlyName],[Xml]) VALUES (@n,@x)", conn);
        cmd.Parameters.AddWithValue("@n", friendlyName ?? "");
        cmd.Parameters.AddWithValue("@x", Encrypt(element.ToString(SaveOptions.DisableFormatting), encryptionKey));
        cmd.ExecuteNonQuery();
    }
}
