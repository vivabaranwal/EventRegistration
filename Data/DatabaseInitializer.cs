using System.Reflection;
using Npgsql;

namespace EventRegistration.Data;

/// <summary>
/// Applies db/schema.sql and seeds two sample events, in the background, retrying until
/// the database answers. The web app starts serving immediately either way, so a missing or
/// sleeping database never causes a crash loop.
/// </summary>
public sealed class DatabaseInitializer : BackgroundService
{
    // Any constant works; it stops two instances from applying the schema at the same moment.
    private const long SchemaLockKey = 727_411_2025;

    private readonly Database _db;
    private readonly DatabaseStatus _status;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(Database db, DatabaseStatus status, IConfiguration configuration, ILogger<DatabaseInitializer> logger)
    {
        _db = db;
        _status = status;
        _configuration = configuration;
        _logger = logger;
    }

    public static string LoadSchema()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("EventRegistration.db.schema.sql")
            ?? throw new InvalidOperationException("Embedded db/schema.sql is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal const string SeedSql =
        "INSERT INTO events (title, description, venue, starts_at, ends_at, capacity, is_published) " +
        "SELECT v.title, v.description, v.venue, v.starts_at, v.ends_at, v.capacity, TRUE FROM (VALUES " +
        "(@t1, @d1, @v1, @s1::timestamptz, @e1::timestamptz, @c1::int), " +
        "(@t2, @d2, @v2, @s2::timestamptz, @e2::timestamptz, @c2::int)) " +
        "AS v (title, description, venue, starts_at, ends_at, capacity) " +
        "WHERE NOT EXISTS (SELECT 1 FROM events)";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_db.ConfigurationError is not null)
        {
            _status.Set(DatabaseState.Error, _db.ConfigurationError);
            _logger.LogError("Database configuration error: {Message}", _db.ConfigurationError);
            return;
        }

        if (!_db.IsConfigured)
        {
            _status.Set(DatabaseState.NotConfigured, "Database not configured: set DATABASE_URL (Neon connection string).");
            _logger.LogWarning("No database configured. Set DATABASE_URL or ConnectionStrings__DefaultConnection.");
            return;
        }

        _status.Set(DatabaseState.Initializing, "Connecting to the database and applying the schema.");
        var delay = TimeSpan.FromSeconds(3);
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                await ApplySchemaAndSeedAsync(stoppingToken);
                _status.Set(DatabaseState.Ready, "Connected; schema is up to date.");
                _logger.LogInformation("Database schema applied (attempt {Attempt}).", attempt);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // The exception text can name the host; keep it in the server log only.
                _logger.LogError(ex, "Database initialisation failed (attempt {Attempt}); retrying in {Delay}.", attempt, delay);
                _status.Set(DatabaseState.Error, $"Cannot reach the database yet (attempt {attempt}); retrying.");
            }

            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { return; }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
        }
    }

    internal async Task ApplySchemaAndSeedAsync(CancellationToken ct)
    {
        await using var conn = await _db.Require().OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", conn, tx))
        {
            lockCmd.Parameters.AddWithValue("key", SchemaLockKey);
            await lockCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var schemaCmd = new NpgsqlCommand(LoadSchema(), conn, tx))
        {
            await schemaCmd.ExecuteNonQueryAsync(ct);
        }

        if (!string.Equals(_configuration["SEED_SAMPLE_EVENTS"], "false", StringComparison.OrdinalIgnoreCase))
        {
            await using var seed = new NpgsqlCommand(SeedSql, conn, tx);
            foreach (var (name, value) in SampleEvents.Parameters(DateTimeOffset.UtcNow))
                seed.Parameters.AddWithValue(name, value);
            var inserted = await seed.ExecuteNonQueryAsync(ct);
            if (inserted > 0) _logger.LogInformation("Seeded {Count} sample events.", inserted);
        }

        await tx.CommitAsync(ct);
    }
}

/// <summary>The two sample events created on first run, a few weeks ahead of the first start.</summary>
public static class SampleEvents
{
    public static IEnumerable<(string Name, object Value)> Parameters(DateTimeOffset now)
    {
        // 10:00 India time (04:30 UTC) on a day three and six weeks from now.
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddHours(4.5);
        var workshopStart = day.AddDays(21);
        var hackathonStart = day.AddDays(42);

        yield return ("t1", "Club Workshop: Build and Ship Your First Web App");
        yield return ("d1", "A hands-on, beginner-friendly workshop run by the club. Bring a laptop; we will build a small web app together and put it online by the end of the session.");
        yield return ("v1", "BEL Block, Seminar Hall 2");
        yield return ("s1", workshopStart.UtcDateTime);
        yield return ("e1", workshopStart.AddHours(3).UtcDateTime);
        yield return ("c1", 60);

        yield return ("t2", "Campus Hackathon: 24-Hour Build Sprint");
        yield return ("d2", "A 24-hour team hackathon. Teams of up to four, mentors on site, food provided, and prizes for the top three projects. Register individually; teams form at the kickoff.");
        yield return ("v2", "BEL Block, Innovation Lab");
        yield return ("s2", hackathonStart.UtcDateTime);
        yield return ("e2", hackathonStart.AddHours(24).UtcDateTime);
        yield return ("c2", 120);
    }
}
