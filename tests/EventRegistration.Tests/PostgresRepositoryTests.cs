using EventRegistration.Data;
using EventRegistration.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace EventRegistration.Tests;

/// <summary>Runs only when TEST_POSTGRES_CONNECTION points at a Postgres server (CI starts one).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION")))
            Skip = "Set TEST_POSTGRES_CONNECTION to run the Postgres tests.";
    }
}

public sealed class PostgresRepositoryTests : IAsyncLifetime
{
    private readonly string _dbName = "er_test_" + Guid.NewGuid().ToString("N")[..12];
    private string _adminConnection = string.Empty;
    private Database _db = null!;
    private PostgresEventRepository _repo = null!;
    private IConfiguration _config = null!;

    public async Task InitializeAsync()
    {
        var raw = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION");
        if (string.IsNullOrWhiteSpace(raw)) return;
        _adminConnection = raw;
        await using (var conn = new NpgsqlConnection(_adminConnection))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {_dbName}", conn);
            await cmd.ExecuteNonQueryAsync();
        }
        var cs = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = _dbName }.ConnectionString;
        _config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = cs }).Build();
        _db = new Database(_config);
        _repo = new PostgresEventRepository(_db);
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_adminConnection)) return;
        await _db.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_adminConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_dbName} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task InitSchemaAsync(bool seed = false)
    {
        var config = new ConfigurationBuilder().AddConfiguration(_config)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SEED_SAMPLE_EVENTS"] = seed ? "true" : "false" }).Build();
        var init = new DatabaseInitializer(_db, new DatabaseStatus(), config, NullLogger<DatabaseInitializer>.Instance);
        await init.ApplySchemaAndSeedAsync(CancellationToken.None);
    }

    private static EventItem NewEvent(int capacity, DateTimeOffset? start = null) => new()
    {
        Title = "Workshop", Description = "Desc", Venue = "Hall",
        StartsAt = start ?? DateTimeOffset.UtcNow.AddDays(5),
        EndsAt = (start ?? DateTimeOffset.UtcNow.AddDays(5)).AddHours(2),
        Capacity = capacity,
    };

    private static Registration Reg(int eventId, string email) => new()
    {
        EventId = eventId, Name = "Asha", Email = email, PhoneNumber = "9876543210", College = "DEI", Department = "CSE", Year = 2,
    };

    [PostgresFact]
    public async Task Schema_is_idempotent_and_seeds_two_events_once()
    {
        await InitSchemaAsync(seed: true);
        await InitSchemaAsync(seed: true);
        var events = await _repo.ListEventsAsync(true, false, DateTimeOffset.UtcNow);
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.True(e.StartsAt > DateTimeOffset.UtcNow));
        Assert.Contains(events, e => e.Title.Contains("Workshop"));
        Assert.Contains(events, e => e.Title.Contains("Hackathon"));
    }

    [PostgresFact]
    public async Task Capacity_and_duplicates_are_enforced_in_the_database()
    {
        await InitSchemaAsync();
        var id = await _repo.CreateEventAsync(NewEvent(capacity: 2));
        var now = DateTimeOffset.UtcNow;

        Assert.Equal(AddRegistrationOutcome.Added, (await _repo.AddRegistrationAsync(Reg(id, "a@example.com"), now)).Outcome);
        Assert.Equal(AddRegistrationOutcome.Duplicate, (await _repo.AddRegistrationAsync(Reg(id, "a@example.com"), now)).Outcome);
        Assert.True(await _repo.IsEmailRegisteredAsync(id, "a@example.com"));
        Assert.Equal(AddRegistrationOutcome.Added, (await _repo.AddRegistrationAsync(Reg(id, "b@example.com"), now)).Outcome);
        Assert.Equal(AddRegistrationOutcome.Full, (await _repo.AddRegistrationAsync(Reg(id, "c@example.com"), now)).Outcome);
        Assert.Equal(AddRegistrationOutcome.EventNotFound, (await _repo.AddRegistrationAsync(Reg(9999, "d@example.com"), now)).Outcome);
        Assert.Equal(2, (await _repo.GetEventAsync(id))!.RegisteredCount);
    }

    [PostgresFact]
    public async Task Concurrent_registrations_never_overbook()
    {
        await InitSchemaAsync();
        var id = await _repo.CreateEventAsync(NewEvent(capacity: 5));
        var results = await Task.WhenAll(Enumerable.Range(0, 30)
            .Select(i => Task.Run(() => _repo.AddRegistrationAsync(Reg(id, $"p{i}@example.com"), DateTimeOffset.UtcNow))));
        Assert.Equal(5, results.Count(r => r.Outcome == AddRegistrationOutcome.Added));
        Assert.Equal(5, (await _repo.GetEventAsync(id))!.RegisteredCount);
    }

    [PostgresFact]
    public async Task Started_events_are_closed()
    {
        await InitSchemaAsync();
        var id = await _repo.CreateEventAsync(NewEvent(10, DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.Equal(AddRegistrationOutcome.Closed, (await _repo.AddRegistrationAsync(Reg(id, "a@example.com"), DateTimeOffset.UtcNow)).Outcome);
        Assert.Empty(await _repo.ListEventsAsync(false, true, DateTimeOffset.UtcNow.AddHours(2)));
    }

    [PostgresFact]
    public async Task Search_treats_wildcards_literally_and_round_trips_everything()
    {
        await InitSchemaAsync();
        var id = await _repo.CreateEventAsync(NewEvent(10));
        var now = DateTimeOffset.UtcNow;
        await _repo.AddRegistrationAsync(Reg(id, "under_score@example.com"), now);
        await _repo.AddRegistrationAsync(Reg(id, "underXscore@example.com"), now);

        Assert.Single(await _repo.ListRegistrationsAsync(id, "under_", 100));
        Assert.Equal(2, (await _repo.ListRegistrationsAsync(id, null, 100)).Count);
        Assert.Empty(await _repo.ListRegistrationsAsync(id, "'; DROP TABLE registrations; --", 100));

        var ev = (await _repo.GetEventAsync(id))!;
        ev.Title = "Renamed";
        ev.Capacity = 20;
        Assert.True(await _repo.UpdateEventAsync(ev));
        Assert.Equal("Renamed", (await _repo.GetEventAsync(id))!.Title);

        var reg = (await _repo.ListRegistrationsAsync(id, null, 1))[0];
        Assert.Equal(reg.Email, (await _repo.GetRegistrationAsync(reg.Id))!.Email);

        await _repo.AddContactMessageAsync(new ContactMessage { Name = "R", Email = "r@example.com", Message = "Hi\nthere" });
        Assert.Equal("Hi\nthere", Assert.Single(await _repo.ListContactMessagesAsync(10)).Message);

        await _repo.AddEmailLogAsync(new EmailLogEntry { RegistrationId = reg.Id, Recipient = reg.Email, Subject = "S", Status = "sent", Attempts = 1 });
        var log = Assert.Single(await _repo.ListEmailLogAsync(10));
        Assert.Equal("sent", log.Status);
        Assert.Equal(reg.Id, log.RegistrationId);
    }

    [PostgresFact]
    public async Task Confirmation_codes_are_stored_unique_and_found()
    {
        await InitSchemaAsync();
        var id = await _repo.CreateEventAsync(NewEvent(10));
        var now = DateTimeOffset.UtcNow;
        var a = Reg(id, "a@example.com");
        var b = Reg(id, "b@example.com");
        await _repo.AddRegistrationAsync(a, now);
        await _repo.AddRegistrationAsync(b, now);

        Assert.True(ConfirmationCodes.LooksValid(a.ConfirmationCode));
        Assert.NotEqual(a.ConfirmationCode, b.ConfirmationCode);
        var found = await _repo.GetRegistrationByCodeAsync(a.ConfirmationCode);
        Assert.Equal("a@example.com", found!.Email);
        Assert.Equal(a.ConfirmationCode, found.ConfirmationCode);
        Assert.Null(await _repo.GetRegistrationByCodeAsync(ConfirmationCodes.New()));
    }

    [PostgresFact]
    public async Task Deleting_a_registration_frees_the_seat_and_keeps_the_email_log()
    {
        await InitSchemaAsync();
        var id = await _repo.CreateEventAsync(NewEvent(capacity: 1));
        var now = DateTimeOffset.UtcNow;
        var first = Reg(id, "a@example.com");
        var added = await _repo.AddRegistrationAsync(first, now);
        await _repo.AddEmailLogAsync(new EmailLogEntry { RegistrationId = added.RegistrationId, Recipient = first.Email, Subject = "S", Status = "skipped" });
        Assert.Equal(AddRegistrationOutcome.Full, (await _repo.AddRegistrationAsync(Reg(id, "b@example.com"), now)).Outcome);

        Assert.True(await _repo.DeleteRegistrationAsync(added.RegistrationId));
        Assert.False(await _repo.DeleteRegistrationAsync(added.RegistrationId));
        Assert.Null(await _repo.GetRegistrationByCodeAsync(first.ConfirmationCode));
        Assert.Equal(0, (await _repo.GetEventAsync(id))!.RegisteredCount);
        Assert.Null(Assert.Single(await _repo.ListEmailLogAsync(10)).RegistrationId);
        Assert.Equal(AddRegistrationOutcome.Added, (await _repo.AddRegistrationAsync(Reg(id, "b@example.com"), now)).Outcome);
    }

    [PostgresFact]
    public async Task Deleting_an_event_removes_its_registrations()
    {
        await InitSchemaAsync();
        var keep = await _repo.CreateEventAsync(NewEvent(10));
        var gone = await _repo.CreateEventAsync(NewEvent(10));
        var now = DateTimeOffset.UtcNow;
        await _repo.AddRegistrationAsync(Reg(keep, "a@example.com"), now);
        var doomed = Reg(gone, "a@example.com");
        await _repo.AddRegistrationAsync(doomed, now);

        Assert.True(await _repo.DeleteEventAsync(gone));
        Assert.False(await _repo.DeleteEventAsync(gone));
        Assert.Null(await _repo.GetEventAsync(gone));
        Assert.Null(await _repo.GetRegistrationByCodeAsync(doomed.ConfirmationCode));
        Assert.Single(await _repo.ListEventsAsync(true, false, now));
        Assert.Single(await _repo.ListRegistrationsAsync(keep, null, 10));
    }

    [PostgresFact]
    public async Task Schema_upgrade_gives_older_registrations_a_code()
    {
        // A database created before confirmation codes existed, with one registration in it.
        await using (var conn = await _db.Require().OpenConnectionAsync())
        {
            const string oldSchema =
                "CREATE TABLE events (id INTEGER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, title VARCHAR(150) NOT NULL, " +
                "description VARCHAR(4000) NOT NULL, venue VARCHAR(200) NOT NULL, starts_at TIMESTAMPTZ NOT NULL, ends_at TIMESTAMPTZ NOT NULL, " +
                "capacity INTEGER NOT NULL, is_published BOOLEAN NOT NULL DEFAULT TRUE, created_at TIMESTAMPTZ NOT NULL DEFAULT now(), " +
                "updated_at TIMESTAMPTZ NOT NULL DEFAULT now());" +
                "CREATE TABLE registrations (id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY, event_id INTEGER NOT NULL REFERENCES events (id) ON DELETE CASCADE, " +
                "name VARCHAR(100) NOT NULL, email VARCHAR(150) NOT NULL, phone VARCHAR(20) NOT NULL, college VARCHAR(200) NOT NULL, " +
                "department VARCHAR(100) NOT NULL, year SMALLINT NOT NULL, created_at TIMESTAMPTZ NOT NULL DEFAULT now(), " +
                "CONSTRAINT uq_registrations_event_email UNIQUE (event_id, email));" +
                "INSERT INTO events (title, description, venue, starts_at, ends_at, capacity) VALUES ('Old', 'D', 'V', now() + interval '1 day', now() + interval '2 days', 5);" +
                "INSERT INTO registrations (event_id, name, email, phone, college, department, year) VALUES (1, 'Old Timer', 'old@example.com', '9876543210', 'DEI', 'CSE', 1);";
            await using var cmd = new NpgsqlCommand(oldSchema, conn);
            await cmd.ExecuteNonQueryAsync();
        }

        await InitSchemaAsync();
        await InitSchemaAsync();

        var reg = Assert.Single(await _repo.ListRegistrationsAsync(1, null, 10));
        Assert.True(ConfirmationCodes.LooksValid(reg.ConfirmationCode));
        Assert.Equal("old@example.com", (await _repo.GetRegistrationByCodeAsync(reg.ConfirmationCode))!.Email);
    }
}

public sealed class PostgresKeyStoreTests
{
    [PostgresFact]
    public void Data_protection_keys_are_stored_and_read_back()
    {
        var raw = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION")!;
        var dbName = "er_keys_" + Guid.NewGuid().ToString("N")[..12];
        using (var conn = new NpgsqlConnection(raw)) { conn.Open(); new NpgsqlCommand($"CREATE DATABASE {dbName}", conn).ExecuteNonQuery(); }
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(raw) { Database = dbName }.ConnectionString;
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = cs }).Build();
            var db = new Database(config);
            var repo = new PostgresXmlRepository(db, NullLogger.Instance);
            Assert.Empty(repo.GetAllElements());
            repo.StoreElement(new System.Xml.Linq.XElement("key", new System.Xml.Linq.XAttribute("id", "k1")), "key-k1");
            var again = new PostgresXmlRepository(db, NullLogger.Instance).GetAllElements();
            Assert.Equal("k1", Assert.Single(again).Attribute("id")!.Value);
            db.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            using var conn = new NpgsqlConnection(raw);
            conn.Open();
            new NpgsqlCommand($"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)", conn).ExecuteNonQuery();
        }
    }
}
