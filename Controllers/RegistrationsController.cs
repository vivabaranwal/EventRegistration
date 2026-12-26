using EventRegistration.Data;
using EventRegistration.Infrastructure;
using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Services.Email;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace EventRegistration.Controllers;

public class RegistrationViewModel
{
    public required Registration Registration { get; init; }
    public required EventItem Event { get; init; }
    public bool CanCancel { get; init; }
    public bool JustRegistered { get; init; }
    public bool EmailConfigured { get; init; }
}

/// <summary>
/// The attendee's own view of a registration, reached through the confirmation link
/// (/registrations/{code}) shown after registering and sent in the confirmation email.
/// </summary>
[Route("registrations")]
public class RegistrationsController : Controller
{
    private readonly IEventRepository _repository;
    private readonly RegistrationService _registrations;
    private readonly IOptionsMonitor<SmtpOptions> _smtp;
    private readonly TimeProvider _clock;
    private readonly ILogger<RegistrationsController> _logger;

    public RegistrationsController(IEventRepository repository, RegistrationService registrations,
        IOptionsMonitor<SmtpOptions> smtp, TimeProvider clock, ILogger<RegistrationsController> logger)
    {
        _repository = repository;
        _registrations = registrations;
        _smtp = smtp;
        _clock = clock;
        _logger = logger;
    }

    [HttpGet("{code}")]
    public async Task<IActionResult> Show(string code, CancellationToken ct)
    {
        if (!ConfirmationCodes.LooksValid(code)) return NotFound();
        var registration = await _repository.GetRegistrationByCodeAsync(code, ct);
        if (registration is null) return NotFound();
        var ev = await _repository.GetEventAsync(registration.EventId, ct);
        if (ev is null) return NotFound();

        // The link is a bearer secret: keep it out of shared caches and referrers.
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return View(new RegistrationViewModel
        {
            Registration = registration,
            Event = ev,
            CanCancel = ev.StartsAt > _clock.GetUtcNow(),
            JustRegistered = TempData["JustRegistered"] is true,
            EmailConfigured = _smtp.CurrentValue.IsConfigured,
        });
    }

    [HttpPost("{code}/cancel")]
    [EnableRateLimiting(RateLimitPolicies.Register)]
    public async Task<IActionResult> Cancel(string code, CancellationToken ct)
    {
        var result = await _registrations.CancelAsync(code, ct);
        switch (result.Outcome)
        {
            case CancelOutcome.Cancelled:
                _logger.LogInformation("A registration for event {EventId} was cancelled by the attendee.", result.Event!.Id);
                TempData.Set(FlashKind.Success, result.Message);
                return result.Event.IsPublished
                    ? RedirectToAction(nameof(EventsController.Details), "Events", new { id = result.Event.Id })
                    : RedirectToAction(nameof(HomeController.Index), "Home");
            case CancelOutcome.Closed:
                TempData.Set(FlashKind.Warning, result.Message);
                return RedirectToAction(nameof(Show), new { code });
            default:
                return NotFound();
        }
    }
}
