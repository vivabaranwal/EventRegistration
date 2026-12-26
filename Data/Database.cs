using Npgsql;

namespace EventRegistration.Data;

/// <summary>Holds the Npgsql data source, or nothing when no connection string is set.</summary>
public sealed class Database : IAsyncDisposable
{
    public NpgsqlDataSource? DataSource { get; }
    public string? ConfigurationError { get; }

    public Database(IConfiguration configuration)
    {
        try
        {
            var connectionString = ConnectionStringResolver.Resolve(configuration);
            if (connectionString is null) return;

            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            // Free Neon computes sleep after 5 idle minutes; give the wake-up time to finish.
            if (!builder.ContainsKey("Timeout")) builder.Timeout = 30;
            if (!builder.ContainsKey("Command Timeout")) builder.CommandTimeout = 30;
            if (!builder.ContainsKey("Maximum Pool Size")) builder.MaxPoolSize = 10;
            DataSource = NpgsqlDataSource.Create(builder.ConnectionString);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            // Never echo the value: it holds the password.
            ConfigurationError = "The database connection string could not be read. Check DATABASE_URL.";
        }
    }

    public bool IsConfigured => DataSource is not null;

    public NpgsqlDataSource Require() => DataSource ?? throw new DatabaseNotConfiguredException();

    public ValueTask DisposeAsync() => DataSource?.DisposeAsync() ?? ValueTask.CompletedTask;
}
