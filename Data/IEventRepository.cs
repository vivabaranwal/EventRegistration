using EventRegistration.Models;

namespace EventRegistration.Data;

public enum AddRegistrationOutcome
{
    Added,
    Duplicate,
    Full,
    Closed,
    EventNotFound
}

public sealed record AddRegistrationResult(AddRegistrationOutcome Outcome, long RegistrationId = 0);

/// <summary>
/// All data access. The Postgres implementation uses plain ADO.NET with parameterised
/// queries; tests use an in-memory implementation with the same rules.
/// </summary>
public interface IEventRepository
{
    Task<IReadOnlyList<EventItem>> ListEventsAsync(bool includeUnpublished, bool upcomingOnly, DateTimeOffset now, CancellationToken ct = default);
    Task<EventItem?> GetEventAsync(int id, CancellationToken ct = default);
    Task<int> CreateEventAsync(EventItem ev, CancellationToken ct = default);
    Task<bool> UpdateEventAsync(EventItem ev, CancellationToken ct = default);

    /// <summary>Deletes the event; its registrations go with it (ON DELETE CASCADE).</summary>
    Task<bool> DeleteEventAsync(int id, CancellationToken ct = default);

    Task<bool> IsEmailRegisteredAsync(int eventId, string normalizedEmail, CancellationToken ct = default);

    /// <summary>
    /// Saves a registration atomically: the capacity check, the duplicate check and the
    /// insert happen under one lock, so two people can never take the last seat.
    /// Fills in <see cref="Registration.ConfirmationCode"/> when it is empty.
    /// </summary>
    Task<AddRegistrationResult> AddRegistrationAsync(Registration registration, DateTimeOffset now, CancellationToken ct = default);

    Task<Registration?> GetRegistrationAsync(long id, CancellationToken ct = default);
    Task<Registration?> GetRegistrationByCodeAsync(string confirmationCode, CancellationToken ct = default);
    Task<bool> DeleteRegistrationAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<Registration>> ListRegistrationsAsync(int eventId, string? search, int limit, CancellationToken ct = default);

    Task AddContactMessageAsync(ContactMessage message, CancellationToken ct = default);
    Task<IReadOnlyList<ContactMessage>> ListContactMessagesAsync(int limit, CancellationToken ct = default);

    Task AddEmailLogAsync(EmailLogEntry entry, CancellationToken ct = default);
    Task<IReadOnlyList<EmailLogEntry>> ListEmailLogAsync(int limit, CancellationToken ct = default);
}

public sealed class DatabaseNotConfiguredException : Exception
{
    public DatabaseNotConfiguredException()
        : base("The database is not configured. Set DATABASE_URL or ConnectionStrings__DefaultConnection.") { }
}
