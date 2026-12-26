using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Npgsql;

namespace EventRegistration.Data;

/// <summary>
/// Stores data-protection keys in Postgres. Without this, every restart (Render free spins the
/// app down when idle) would sign the admin out and break forms that were open in a browser.
/// </summary>
public sealed class PostgresXmlRepository : IXmlRepository
{
    internal const string CreateTableSql =
        "CREATE TABLE IF NOT EXISTS data_protection_keys (id INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, " +
        "friendly_name VARCHAR(200) NULL, xml TEXT NOT NULL, created_at TIMESTAMPTZ NOT NULL DEFAULT now())";

    private readonly Database _db;
    private readonly ILogger _logger;
    private bool _tableReady;

    public PostgresXmlRepository(Database db, ILogger logger)
    {
        _db = db;
        _logger = logger;
    }

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        try
        {
            EnsureTable();
            using var cmd = _db.Require().CreateCommand("SELECT xml FROM data_protection_keys ORDER BY id");
            using var reader = cmd.ExecuteReader();
            var list = new List<XElement>();
            while (reader.Read()) list.Add(XElement.Parse(reader.GetString(0)));
            return list;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            // Database not reachable yet: keys live in memory until it is.
            _logger.LogWarning(ex, "Could not read data-protection keys from the database.");
            return Array.Empty<XElement>();
        }
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        try
        {
            EnsureTable();
            using var cmd = _db.Require().CreateCommand("INSERT INTO data_protection_keys (friendly_name, xml) VALUES (@name, @xml)");
            cmd.Parameters.AddWithValue("name", friendlyName.Length > 200 ? friendlyName[..200] : friendlyName);
            cmd.Parameters.AddWithValue("xml", element.ToString(SaveOptions.DisableFormatting));
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not save a data-protection key; it will last until the next restart.");
        }
    }

    private void EnsureTable()
    {
        if (_tableReady) return;
        using var cmd = _db.Require().CreateCommand(CreateTableSql);
        cmd.ExecuteNonQuery();
        _tableReady = true;
    }
}
