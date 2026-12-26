using System.Data.Common;
using EventRegistration.Models;
using Npgsql;

namespace EventRegistration.Data;

/// <summary>ADO.NET repository for PostgreSQL. Every value goes in as a parameter.</summary>
public sealed class PostgresEventRepository : IEventRepository
{
    private readonly Database _db;

    public PostgresEventRepository(Database db) => _db = db;

    private const string EventColumns =
        "e.id, e.title, e.description, e.venue, e.starts_at, e.ends_at, e.capacity, e.is_published, " +
        "(SELECT count(*) FROM registrations r WHERE r.event_id = e.id)::int AS registered_count";

    private const string RegistrationColumns =
        "id, event_id, name, email, phone, college, department, year, created_at, confirmation_code";

    internal const string ListEventsSql =
        "SELECT " + EventColumns + " FROM events e " +
        "WHERE (@include_unpublished OR e.is_published) AND (NOT @upcoming_only OR e.ends_at > @now) " +
        "ORDER BY e.starts_at LIMIT 500";

    internal const string GetEventSql = "SELECT " + EventColumns + " FROM events e WHERE e.id = @id";

    internal const string InsertEventSql =
        "INSERT INTO events (title, description, venue, starts_at, ends_at, capacity, is_published) " +
        "VALUES (@title, @description, @venue, @starts_at, @ends_at, @capacity, @is_published) RETURNING id";

    internal const string UpdateEventSql =
        "UPDATE events SET title = @title, description = @description, venue = @venue, starts_at = @starts_at, " +
        "ends_at = @ends_at, capacity = @capacity, is_published = @is_published, updated_at = now() WHERE id = @id";

    internal const string DeleteEventSql = "DELETE FROM events WHERE id = @id";

    internal const string EmailExistsSql =
        "SELECT EXISTS (SELECT 1 FROM registrations WHERE event_id = @event_id AND email = @email)";

    internal const string LockEventSql =
        "SELECT capacity, starts_at, is_published FROM events WHERE id = @id FOR UPDATE";

    internal const string CountRegistrationsSql =
        "SELECT count(*)::int FROM registrations WHERE event_id = @id";

    internal const string InsertRegistrationSql =
        "INSERT INTO registrations (event_id, name, email, phone, college, department, year, confirmation_code) " +
        "VALUES (@event_id, @name, @email, @phone, @college, @department, @year, @confirmation_code) " +
        "ON CONFLICT ON CONSTRAINT uq_registrations_event_email DO NOTHING RETURNING id";

    internal const string GetRegistrationSql =
        "SELECT " + RegistrationColumns + " FROM registrations WHERE id = @id";

    internal const string GetRegistrationByCodeSql =
        "SELECT " + RegistrationColumns + " FROM registrations WHERE confirmation_code = @code";

    internal const string DeleteRegistrationSql = "DELETE FROM registrations WHERE id = @id";

    internal const string ListRegistrationsSql =
        "SELECT " + RegistrationColumns + " FROM registrations WHERE event_id = @event_id " +
        "AND (@pattern = '' OR name ILIKE @pattern OR email ILIKE @pattern OR college ILIKE @pattern " +
        "OR department ILIKE @pattern OR phone ILIKE @pattern) " +
        "ORDER BY created_at, id LIMIT @limit";

    internal const string InsertContactSql =
        "INSERT INTO contact_messages (name, email, message) VALUES (@name, @email, @message)";

    internal const string ListContactSql =
        "SELECT id, name, email, message, created_at FROM contact_messages ORDER BY created_at DESC, id DESC LIMIT @limit";

    internal const string InsertEmailLogSql =
        "INSERT INTO email_log (registration_id, recipient, subject, status, attempts, error) " +
        "VALUES (@registration_id, @recipient, @subject, @status, @attempts, @error)";

    internal const string ListEmailLogSql =
        "SELECT id, registration_id, recipient, subject, status, attempts, error, created_at FROM email_log " +
        "ORDER BY created_at DESC, id DESC LIMIT @limit";

    public async Task<IReadOnlyList<EventItem>> ListEventsAsync(bool includeUnpublished, bool upcomingOnly, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(ListEventsSql);
        cmd.Parameters.AddWithValue("include_unpublished", includeUnpublished);
        cmd.Parameters.AddWithValue("upcoming_only", upcomingOnly);
        cmd.Parameters.AddWithValue("now", now.ToUniversalTime());
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<EventItem>();
        while (await reader.ReadAsync(ct)) list.Add(ReadEvent(reader));
        return list;
    }

    public async Task<EventItem?> GetEventAsync(int id, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(GetEventSql);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadEvent(reader) : null;
    }

    public async Task<int> CreateEventAsync(EventItem ev, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(InsertEventSql);
        AddEventParameters(cmd, ev);
        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<bool> UpdateEventAsync(EventItem ev, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(UpdateEventSql);
        AddEventParameters(cmd, ev);
        cmd.Parameters.AddWithValue("id", ev.Id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> DeleteEventAsync(int id, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(DeleteEventSql);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> IsEmailRegisteredAsync(int eventId, string normalizedEmail, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(EmailExistsSql);
        cmd.Parameters.AddWithValue("event_id", eventId);
        cmd.Parameters.AddWithValue("email", normalizedEmail);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task<AddRegistrationResult> AddRegistrationAsync(Registration registration, DateTimeOffset now, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(registration.ConfirmationCode))
            registration.ConfirmationCode = ConfirmationCodes.New();

        await using var conn = await _db.Require().OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        int capacity;
        await using (var lockCmd = new NpgsqlCommand(LockEventSql, conn, tx))
        {
            lockCmd.Parameters.AddWithValue("id", registration.EventId);
            await using var reader = await lockCmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return new AddRegistrationResult(AddRegistrationOutcome.EventNotFound);

            capacity = reader.GetInt32(0);
            var startsAt = reader.GetFieldValue<DateTimeOffset>(1);
            var published = reader.GetBoolean(2);
            if (!published || startsAt <= now)
                return new AddRegistrationResult(AddRegistrationOutcome.Closed);
        }

        await using (var countCmd = new NpgsqlCommand(CountRegistrationsSql, conn, tx))
        {
            countCmd.Parameters.AddWithValue("id", registration.EventId);
            var count = (int)(await countCmd.ExecuteScalarAsync(ct))!;
            if (count >= capacity)
                return new AddRegistrationResult(AddRegistrationOutcome.Full);
        }

        object? newId;
        await using (var insert = new NpgsqlCommand(InsertRegistrationSql, conn, tx))
        {
            insert.Parameters.AddWithValue("event_id", registration.EventId);
            insert.Parameters.AddWithValue("name", registration.Name);
            insert.Parameters.AddWithValue("email", registration.Email);
            insert.Parameters.AddWithValue("phone", registration.PhoneNumber);
            insert.Parameters.AddWithValue("college", registration.College);
            insert.Parameters.AddWithValue("department", registration.Department);
            insert.Parameters.AddWithValue("year", (short)registration.Year);
            insert.Parameters.AddWithValue("confirmation_code", registration.ConfirmationCode);
            newId = await insert.ExecuteScalarAsync(ct);
        }

        if (newId is null)
            return new AddRegistrationResult(AddRegistrationOutcome.Duplicate);

        await tx.CommitAsync(ct);
        return new AddRegistrationResult(AddRegistrationOutcome.Added, (long)newId);
    }

    public async Task<Registration?> GetRegistrationAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(GetRegistrationSql);
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRegistration(reader) : null;
    }

    public async Task<Registration?> GetRegistrationByCodeAsync(string confirmationCode, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(GetRegistrationByCodeSql);
        cmd.Parameters.AddWithValue("code", confirmationCode);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRegistration(reader) : null;
    }

    public async Task<bool> DeleteRegistrationAsync(long id, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(DeleteRegistrationSql);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<IReadOnlyList<Registration>> ListRegistrationsAsync(int eventId, string? search, int limit, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(ListRegistrationsSql);
        cmd.Parameters.AddWithValue("event_id", eventId);
        cmd.Parameters.AddWithValue("pattern", ToLikePattern(search));
        cmd.Parameters.AddWithValue("limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<Registration>();
        while (await reader.ReadAsync(ct)) list.Add(ReadRegistration(reader));
        return list;
    }

    public async Task AddContactMessageAsync(ContactMessage message, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(InsertContactSql);
        cmd.Parameters.AddWithValue("name", message.Name);
        cmd.Parameters.AddWithValue("email", message.Email);
        cmd.Parameters.AddWithValue("message", message.Message);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ContactMessage>> ListContactMessagesAsync(int limit, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(ListContactSql);
        cmd.Parameters.AddWithValue("limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ContactMessage>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ContactMessage
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Email = reader.GetString(2),
                Message = reader.GetString(3),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(4),
            });
        }
        return list;
    }

    public async Task AddEmailLogAsync(EmailLogEntry entry, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(InsertEmailLogSql);
        cmd.Parameters.AddWithValue("registration_id", (object?)entry.RegistrationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("recipient", Truncate(entry.Recipient, 150)!);
        cmd.Parameters.AddWithValue("subject", Truncate(entry.Subject, 300)!);
        cmd.Parameters.AddWithValue("status", entry.Status);
        cmd.Parameters.AddWithValue("attempts", entry.Attempts);
        cmd.Parameters.AddWithValue("error", (object?)Truncate(entry.Error, 1000) ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<EmailLogEntry>> ListEmailLogAsync(int limit, CancellationToken ct = default)
    {
        await using var cmd = _db.Require().CreateCommand(ListEmailLogSql);
        cmd.Parameters.AddWithValue("limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<EmailLogEntry>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new EmailLogEntry
            {
                Id = reader.GetInt64(0),
                RegistrationId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                Recipient = reader.GetString(2),
                Subject = reader.GetString(3),
                Status = reader.GetString(4),
                Attempts = reader.GetInt32(5),
                Error = reader.IsDBNull(6) ? null : reader.GetString(6),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(7),
            });
        }
        return list;
    }

    /// <summary>Turns user search text into an ILIKE pattern with %, _ and \ escaped.</summary>
    internal static string ToLikePattern(string? search)
    {
        if (string.IsNullOrWhiteSpace(search)) return string.Empty;
        var escaped = search.Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return "%" + escaped + "%";
    }

    private static void AddEventParameters(NpgsqlCommand cmd, EventItem ev)
    {
        cmd.Parameters.AddWithValue("title", ev.Title);
        cmd.Parameters.AddWithValue("description", ev.Description);
        cmd.Parameters.AddWithValue("venue", ev.Venue);
        cmd.Parameters.AddWithValue("starts_at", ev.StartsAt.ToUniversalTime());
        cmd.Parameters.AddWithValue("ends_at", ev.EndsAt.ToUniversalTime());
        cmd.Parameters.AddWithValue("capacity", ev.Capacity);
        cmd.Parameters.AddWithValue("is_published", ev.IsPublished);
    }

    private static EventItem ReadEvent(DbDataReader r) => new()
    {
        Id = r.GetInt32(0),
        Title = r.GetString(1),
        Description = r.GetString(2),
        Venue = r.GetString(3),
        StartsAt = r.GetFieldValue<DateTimeOffset>(4),
        EndsAt = r.GetFieldValue<DateTimeOffset>(5),
        Capacity = r.GetInt32(6),
        IsPublished = r.GetBoolean(7),
        RegisteredCount = r.GetInt32(8),
    };

    private static Registration ReadRegistration(DbDataReader r) => new()
    {
        Id = r.GetInt64(0),
        EventId = r.GetInt32(1),
        Name = r.GetString(2),
        Email = r.GetString(3),
        PhoneNumber = r.GetString(4),
        College = r.GetString(5),
        Department = r.GetString(6),
        Year = r.GetInt16(7),
        CreatedAt = r.GetFieldValue<DateTimeOffset>(8),
        ConfirmationCode = r.GetString(9),
    };

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
