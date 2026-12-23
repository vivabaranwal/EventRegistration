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
