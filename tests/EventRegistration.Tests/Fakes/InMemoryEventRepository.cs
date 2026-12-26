using EventRegistration.Data;
using EventRegistration.Models;

namespace EventRegistration.Tests.Fakes;

/// <summary>In-memory repository with the same atomic rules as the Postgres one.</summary>
public sealed class InMemoryEventRepository : IEventRepository
{
    private readonly object _gate = new();
    private readonly List<EventItem> _events = new();
    private readonly List<Registration> _registrations = new();
    private readonly List<ContactMessage> _messages = new();
    private readonly List<EmailLogEntry> _emailLog = new();
    private int _nextEventId = 1;
    private long _nextRegistrationId = 1;

    public Func<Exception>? ThrowOnList { get; set; }

    public IReadOnlyList<Registration> Registrations { get { lock (_gate) return _registrations.ToList(); } }
    public IReadOnlyList<ContactMessage> Messages { get { lock (_gate) return _messages.ToList(); } }
    public IReadOnlyList<EmailLogEntry> EmailLog { get { lock (_gate) return _emailLog.ToList(); } }

    public EventItem Seed(string title, DateTimeOffset startsAt, int capacity, bool published = true)
    {
        var ev = new EventItem
        {
            Title = title,
            Description = "Description of " + title,
            Venue = "Main Hall",
            StartsAt = startsAt,
            EndsAt = startsAt.AddHours(2),
            Capacity = capacity,
            IsPublished = published,
        };
        CreateEventAsync(ev).GetAwaiter().GetResult();
        return ev;
    }

    private EventItem WithCount(EventItem e) => new()
    {
        Id = e.Id,
        Title = e.Title,
        Description = e.Description,
        Venue = e.Venue,
        StartsAt = e.StartsAt,
        EndsAt = e.EndsAt,
        Capacity = e.Capacity,
        IsPublished = e.IsPublished,
        RegisteredCount = _registrations.Count(r => r.EventId == e.Id),
    };

    public Task<IReadOnlyList<EventItem>> ListEventsAsync(bool includeUnpublished, bool upcomingOnly, DateTimeOffset now, CancellationToken ct = default)
    {
        if (ThrowOnList is not null) throw ThrowOnList();
        lock (_gate)
        {
            IReadOnlyList<EventItem> list = _events
                .Where(e => includeUnpublished || e.IsPublished)
                .Where(e => !upcomingOnly || e.EndsAt > now)
                .OrderBy(e => e.StartsAt)
                .Select(WithCount)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task<EventItem?> GetEventAsync(int id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var e = _events.FirstOrDefault(x => x.Id == id);
            return Task.FromResult(e is null ? null : WithCount(e));
        }
    }

    public Task<int> CreateEventAsync(EventItem ev, CancellationToken ct = default)
    {
        lock (_gate)
        {
            ev.Id = _nextEventId++;
            _events.Add(ev);
            return Task.FromResult(ev.Id);
        }
    }

    public Task<bool> UpdateEventAsync(EventItem ev, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var index = _events.FindIndex(e => e.Id == ev.Id);
            if (index < 0) return Task.FromResult(false);
            _events[index] = ev;
            return Task.FromResult(true);
        }
    }

    public Task<bool> DeleteEventAsync(int id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var removed = _events.RemoveAll(e => e.Id == id) > 0;
            if (removed)
            {
                var ids = _registrations.Where(r => r.EventId == id).Select(r => r.Id).ToHashSet();
                _registrations.RemoveAll(r => ids.Contains(r.Id));
                foreach (var entry in _emailLog.Where(e => e.RegistrationId is { } rid && ids.Contains(rid)))
                    entry.RegistrationId = null;
            }
            return Task.FromResult(removed);
        }
    }

    public Task<bool> IsEmailRegisteredAsync(int eventId, string normalizedEmail, CancellationToken ct = default)
    {
        lock (_gate)
            return Task.FromResult(_registrations.Any(r => r.EventId == eventId && r.Email == normalizedEmail));
    }

    public async Task<AddRegistrationResult> AddRegistrationAsync(Registration registration, DateTimeOffset now, CancellationToken ct = default)
    {
        await Task.Yield(); // let concurrent callers interleave
        if (string.IsNullOrEmpty(registration.ConfirmationCode))
            registration.ConfirmationCode = ConfirmationCodes.New();
        lock (_gate)
        {
            var ev = _events.FirstOrDefault(e => e.Id == registration.EventId);
            if (ev is null) return new AddRegistrationResult(AddRegistrationOutcome.EventNotFound);
            if (!ev.IsPublished || ev.StartsAt <= now) return new AddRegistrationResult(AddRegistrationOutcome.Closed);
            if (_registrations.Count(r => r.EventId == ev.Id) >= ev.Capacity) return new AddRegistrationResult(AddRegistrationOutcome.Full);
            if (_registrations.Any(r => r.EventId == ev.Id && r.Email == registration.Email))
                return new AddRegistrationResult(AddRegistrationOutcome.Duplicate);

            var saved = new Registration
            {
                Id = _nextRegistrationId++,
                EventId = registration.EventId,
                Name = registration.Name,
                Email = registration.Email,
                PhoneNumber = registration.PhoneNumber,
                College = registration.College,
                Department = registration.Department,
                Year = registration.Year,
                CreatedAt = now,
                ConfirmationCode = registration.ConfirmationCode,
            };
            _registrations.Add(saved);
            return new AddRegistrationResult(AddRegistrationOutcome.Added, saved.Id);
        }
    }

    public Task<Registration?> GetRegistrationAsync(long id, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(_registrations.FirstOrDefault(r => r.Id == id));
    }

    public Task<Registration?> GetRegistrationByCodeAsync(string confirmationCode, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(_registrations.FirstOrDefault(r => r.ConfirmationCode == confirmationCode));
    }

    public Task<bool> DeleteRegistrationAsync(long id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var removed = _registrations.RemoveAll(r => r.Id == id) > 0;
            if (removed)
                foreach (var entry in _emailLog.Where(e => e.RegistrationId == id))
                    entry.RegistrationId = null;
            return Task.FromResult(removed);
        }
    }

    public Task<IReadOnlyList<Registration>> ListRegistrationsAsync(int eventId, string? search, int limit, CancellationToken ct = default)
    {
        lock (_gate)
        {
            IReadOnlyList<Registration> list = _registrations
                .Where(r => r.EventId == eventId)
                .Where(r => string.IsNullOrEmpty(search) ||
                            new[] { r.Name, r.Email, r.College, r.Department, r.PhoneNumber }
                                .Any(v => v.Contains(search, StringComparison.OrdinalIgnoreCase)))
                .Take(limit)
                .ToList();
            return Task.FromResult(list);
        }
    }

    public Task AddContactMessageAsync(ContactMessage message, CancellationToken ct = default)
    {
        lock (_gate)
        {
            message.Id = _messages.Count + 1;
            message.CreatedAt = DateTimeOffset.UtcNow;
            _messages.Add(message);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ContactMessage>> ListContactMessagesAsync(int limit, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<ContactMessage>>(_messages.AsEnumerable().Reverse().Take(limit).ToList());
    }

    public Task AddEmailLogAsync(EmailLogEntry entry, CancellationToken ct = default)
    {
        lock (_gate)
        {
            entry.Id = _emailLog.Count + 1;
            entry.CreatedAt = DateTimeOffset.UtcNow;
            _emailLog.Add(entry);
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<EmailLogEntry>> ListEmailLogAsync(int limit, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<EmailLogEntry>>(_emailLog.AsEnumerable().Reverse().Take(limit).ToList());
    }
}
