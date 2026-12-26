using EventRegistration.Data;
using EventRegistration.Infrastructure;
using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Services.Email;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EventRegistration.Controllers;

public class RegisterViewModel
{
    public required EventItem Event { get; init; }
    public RegistrationForm Form { get; init; } = new();
    public EventStatus Status { get; init; }
}

[Route("events")]
public class EventsController : Controller
{
    private readonly IEventRepository _repository;
    private readonly RegistrationService _registrations;
    private readonly EmailQueue _emailQueue;
    private readonly TimeProvider _clock;
    private readonly ILogger<EventsController> _logger;

    public EventsController(IEventRepository repository, RegistrationService registrations, EmailQueue emailQueue,
        TimeProvider clock, ILogger<EventsController> logger)
    {
        _repository = repository;
        _registrations = registrations;
        _emailQueue = emailQueue;
        _clock = clock;
        _logger = logger;
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null || !ev.IsPublished) return NotFound();
        ViewData["Status"] = EventRules.GetStatus(ev, _clock.GetUtcNow());
        return View(ev);
    }

    [HttpGet("{id:int}/register")]
    public async Task<IActionResult> Register(int id, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null || !ev.IsPublished) return NotFound();
        return View(new RegisterViewModel { Event = ev, Status = EventRules.GetStatus(ev, _clock.GetUtcNow()) });
    }

    [HttpPost("{id:int}/register")]
    [EnableRateLimiting(RateLimitPolicies.Register)]
    public async Task<IActionResult> Register(int id, [Bind(Prefix = "Form")] RegistrationForm form, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null || !ev.IsPublished) return NotFound();

        if (!string.IsNullOrEmpty(form.Website))
        {
            // Honeypot filled: almost certainly a bot. Pretend nothing happened.
            _logger.LogWarning("Honeypot triggered on event {EventId} registration.", id);
            return RedirectToAction(nameof(Details), new { id });
        }

        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View(new RegisterViewModel { Event = ev, Form = form, Status = EventRules.GetStatus(ev, _clock.GetUtcNow()) });
        }

        var result = await _registrations.RegisterAsync(id, form, ct);
        if (result.Success)
        {
            var registration = result.Registration!;
            if (!_emailQueue.TryEnqueue(new EmailJob(registration.Id)))
                _logger.LogError("Email queue full; confirmation for registration {RegistrationId} not queued.", registration.Id);
            _logger.LogInformation("Registration {RegistrationId} saved for event {EventId}.", registration.Id, id);

            TempData["JustRegistered"] = true;
            return RedirectToAction(nameof(RegistrationsController.Show), "Registrations", new { code = registration.ConfirmationCode });
        }

        Response.StatusCode = result.Outcome switch
        {
            RegisterOutcome.Invalid => StatusCodes.Status400BadRequest,
            RegisterOutcome.EventNotFound => StatusCodes.Status404NotFound,
            _ => StatusCodes.Status409Conflict,
        };
        ModelState.AddModelError(string.Empty, result.Message);
        var fresh = await _repository.GetEventAsync(id, ct) ?? ev;
        return View(new RegisterViewModel { Event = fresh, Form = form, Status = EventRules.GetStatus(fresh, _clock.GetUtcNow()) });
    }

    /// <summary>
    /// The old confirmation URL. Confirmations now live at /registrations/{code}, which keeps
    /// working after a refresh; anyone landing here goes to the event page instead.
    /// </summary>
    [HttpGet("{id:int}/registered")]
    public IActionResult Registered(int id) => RedirectToAction(nameof(Details), new { id });
}
