using EventRegistration.Data;
using EventRegistration.Models;

namespace EventRegistration.Services;

public enum RegisterOutcome
{
    Registered,
    Invalid,
    EventNotFound,
    Closed,
    Full,
    Duplicate
}

public sealed record RegisterResult(RegisterOutcome Outcome, string Message, Registration? Registration = null)
{
    public bool Success => Outcome == RegisterOutcome.Registered;
}

public enum CancelOutcome
{
    Cancelled,
    NotFound,
    Closed
}

public sealed record CancelResult(CancelOutcome Outcome, string Message, EventItem? Event = null);

/// <summary>The registration rules: valid input, open event, a free seat and one registration per email.</summary>
public sealed class RegistrationService
{
    private readonly IEventRepository _repository;
    private readonly TimeProvider _clock;

    public RegistrationService(IEventRepository repository, TimeProvider clock)
    {
        _repository = repository;
        _clock = clock;
    }

    public const string DuplicateMessage = "This email is already registered for this event. Check your inbox for the confirmation.";
    public const string FullMessage = "Sorry, this event is full. Registrations closed.";
    public const string ClosedMessage = "Registrations closed for this event.";
    public const string NotFoundMessage = "That event does not exist.";
    public const string RegistrationNotFoundMessage = "We couldn't find that registration. It may already have been cancelled.";
    public const string CancelClosedMessage = "This event has already started, so the registration can no longer be cancelled.";

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static Registration ToRegistration(int eventId, RegistrationForm form) => new()
    {
        EventId = eventId,
        Name = form.Name.Trim(),
        Email = NormalizeEmail(form.Email),
        PhoneNumber = form.PhoneNumber.Trim(),
        College = form.College.Trim(),
        Department = form.Department.Trim(),
        Year = form.Year ?? 0,
        ConfirmationCode = ConfirmationCodes.New(),
    };

    public async Task<RegisterResult> RegisterAsync(int eventId, RegistrationForm form, CancellationToken ct = default)
    {
        var errors = ModelValidator.Validate(form);
        if (errors.Count > 0)
            return new RegisterResult(RegisterOutcome.Invalid, string.Join(" ", errors.Select(e => e.ErrorMessage)));

        var now = _clock.GetUtcNow();
        var ev = await _repository.GetEventAsync(eventId, ct);
        if (ev is null || !ev.IsPublished)
            return new RegisterResult(RegisterOutcome.EventNotFound, NotFoundMessage);

        switch (EventRules.GetStatus(ev, now))
        {
            case EventStatus.Started:
            case EventStatus.Unpublished:
                return new RegisterResult(RegisterOutcome.Closed, ClosedMessage);
            case EventStatus.Full:
                return new RegisterResult(RegisterOutcome.Full, FullMessage);
        }

        var registration = ToRegistration(eventId, form);
        if (await _repository.IsEmailRegisteredAsync(eventId, registration.Email, ct))
            return new RegisterResult(RegisterOutcome.Duplicate, DuplicateMessage);

        // The repository re-checks capacity and duplicates atomically (two people racing for the last seat).
        var added = await _repository.AddRegistrationAsync(registration, now, ct);
        switch (added.Outcome)
        {
            case AddRegistrationOutcome.Added:
                registration.Id = added.RegistrationId;
                registration.CreatedAt = now;
                return new RegisterResult(RegisterOutcome.Registered, "Registered", registration);
            case AddRegistrationOutcome.Duplicate:
                return new RegisterResult(RegisterOutcome.Duplicate, DuplicateMessage);
            case AddRegistrationOutcome.Full:
                return new RegisterResult(RegisterOutcome.Full, FullMessage);
            case AddRegistrationOutcome.Closed:
                return new RegisterResult(RegisterOutcome.Closed, ClosedMessage);
            default:
                return new RegisterResult(RegisterOutcome.EventNotFound, NotFoundMessage);
        }
    }

    /// <summary>
    /// Cancels the registration behind a confirmation code, which frees its seat. Allowed
    /// until the event starts; after that the attendee list is the organisers' record.
    /// </summary>
    public async Task<CancelResult> CancelAsync(string? confirmationCode, CancellationToken ct = default)
    {
        if (!ConfirmationCodes.LooksValid(confirmationCode))
            return new CancelResult(CancelOutcome.NotFound, RegistrationNotFoundMessage);

        var registration = await _repository.GetRegistrationByCodeAsync(confirmationCode!, ct);
        if (registration is null)
            return new CancelResult(CancelOutcome.NotFound, RegistrationNotFoundMessage);

        var ev = await _repository.GetEventAsync(registration.EventId, ct);
        if (ev is null)
            return new CancelResult(CancelOutcome.NotFound, RegistrationNotFoundMessage);
        if (ev.StartsAt <= _clock.GetUtcNow())
            return new CancelResult(CancelOutcome.Closed, CancelClosedMessage, ev);

        return await _repository.DeleteRegistrationAsync(registration.Id, ct)
            ? new CancelResult(CancelOutcome.Cancelled, $"Your registration for {ev.Title} is cancelled and your seat has been released.", ev)
            : new CancelResult(CancelOutcome.NotFound, RegistrationNotFoundMessage);
    }
}
