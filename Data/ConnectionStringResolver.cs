using Npgsql;

namespace EventRegistration.Data;

/// <summary>
/// Finds the Postgres connection string. ConnectionStrings__DefaultConnection wins;
/// DATABASE_URL (postgres://user:pass@host:port/db) is the fallback. Either may be a URL.
/// </summary>
public static class ConnectionStringResolver
{
    public static string? Resolve(IConfiguration configuration)
    {
        var fromConnectionStrings = configuration.GetConnectionString("DefaultConnection");
        if (!string.IsNullOrWhiteSpace(fromConnectionStrings))
            return Normalize(fromConnectionStrings);

        var databaseUrl = configuration["DATABASE_URL"];
        if (!string.IsNullOrWhiteSpace(databaseUrl))
            return Normalize(databaseUrl);

        return null;
    }

    private static string Normalize(string value)
    {
        value = value.Trim();
        return IsUrl(value) ? FromDatabaseUrl(value) : value;
    }

    public static bool IsUrl(string value) =>
        value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Converts a postgres:// URL to an Npgsql connection string with SSL Mode=Require.</summary>
    public static string FromDatabaseUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || !IsUrl(url.Trim()))
            throw new FormatException("DATABASE_URL must look like postgres://user:password@host:5432/database");

        if (string.IsNullOrEmpty(uri.Host))
            throw new FormatException("DATABASE_URL has no host.");

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            SslMode = SslMode.Require,
        };

        var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (!string.IsNullOrEmpty(database))
            builder.Database = database;

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            builder.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length > 1)
                builder.Password = Uri.UnescapeDataString(parts[1]);
        }

        foreach (var (key, val) in ParseQuery(uri.Query))
        {
            switch (key.ToLowerInvariant())
            {
                case "sslmode":
                    // Never go weaker than Require on a public network.
                    if (val.Equals("verify-full", StringComparison.OrdinalIgnoreCase)) builder.SslMode = SslMode.VerifyFull;
                    else if (val.Equals("verify-ca", StringComparison.OrdinalIgnoreCase)) builder.SslMode = SslMode.VerifyCA;
                    break;
                case "channel_binding":
                    if (val.Equals("require", StringComparison.OrdinalIgnoreCase)) builder.ChannelBinding = ChannelBinding.Require;
                    break;
            }
        }

        return builder.ConnectionString;
    }

    private static IEnumerable<(string Key, string Value)> ParseQuery(string query)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            yield return (Uri.UnescapeDataString(kv[0]), kv.Length > 1 ? Uri.UnescapeDataString(kv[1]) : string.Empty);
        }
    }
}
