using System.Security.Claims;
using System.Text;
using EventRegistration.Data;
using EventRegistration.Infrastructure;
using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Services.Email;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace EventRegistration.Controllers;

public class AdminDashboardViewModel
{
    public IReadOnlyList<EventItem> Events { get; init; } = Array.Empty<EventItem>();
    public string? SmtpProblem { get; init; }
    public DatabaseState DatabaseState { get; init; }
    public string DatabaseMessage { get; init; } = string.Empty;
}

public class AdminRegistrationsViewModel
{
    public required EventItem Event { get; init; }
    public IReadOnlyList<Registration> Registrations { get; init; } = Array.Empty<Registration>();
    public string? Search { get; init; }
    public string? SmtpProblem { get; init; }
}

public class AdminEventFormViewModel
{
    public int? EventId { get; init; }
    public EventForm Form { get; init; } = new();
    public int RegisteredCount { get; init; }
}

[Route("admin")]
[Authorize(Policy = "Admin")]
public class AdminController : Controller
{
    private const int MaxSearchLength = 100;
    private const int MaxListed = 5000;

    private readonly IEventRepository _repository;
    private readonly AdminAuth _auth;
    private readonly LoginThrottle _throttle;
    private readonly EmailQueue _emailQueue;
    private readonly IOptionsMonitor<SmtpOptions> _smtp;
    private readonly DatabaseStatus _dbStatus;
    private readonly SiteOptions _site;
    private readonly TimeProvider _clock;
    private readonly ILogger<AdminController> _logger;

    public AdminController(IEventRepository repository, AdminAuth auth, LoginThrottle throttle, EmailQueue emailQueue,
        IOptionsMonitor<SmtpOptions> smtp, DatabaseStatus dbStatus, SiteOptions site, TimeProvider clock, ILogger<AdminController> logger)
    {
        _repository = repository;
        _auth = auth;
        _throttle = throttle;
        _emailQueue = emailQueue;
        _smtp = smtp;
        _dbStatus = dbStatus;
        _site = site;
        _clock = clock;
        _logger = logger;
    }

    // ---- Login -------------------------------------------------------------

    [HttpGet("login")]
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        if (_auth.Enabled && User.Identity?.IsAuthenticated == true)
            return RedirectToAction(nameof(Index));
        if (!_auth.Enabled)
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ViewData["Disabled"] = _auth.DisabledReason;
        }
        ViewData["ReturnUrl"] = returnUrl;
        return View();
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.AdminLogin)]
    public async Task<IActionResult> Login([FromForm] string? password, [FromForm] string? returnUrl)
    {
        ViewData["ReturnUrl"] = returnUrl;
        if (!_auth.Enabled)
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ViewData["Disabled"] = _auth.DisabledReason;
            return View();
        }

        var ip = ClientIp.Get(HttpContext);
        if (_throttle.IsLockedOut(ip, out var remaining))
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            ViewData["Error"] = $"Too many wrong passwords. Try again in {Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes))} minutes.";
            return View();
        }

        if (!_auth.Verify(password))
        {
            _throttle.RecordFailure(ip);
            _logger.LogWarning("Failed admin login attempt.");
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            ViewData["Error"] = _throttle.IsLockedOut(ip, out _)
                ? $"Too many wrong passwords. Try again in {(int)LoginThrottle.Lockout.TotalMinutes} minutes."
                : "Wrong password.";
            return View();
        }

        _throttle.RecordSuccess(ip);
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "Admin") }, AdminAuth.Scheme);
        await HttpContext.SignInAsync(AdminAuth.Scheme, new ClaimsPrincipal(identity));
        _logger.LogInformation("Admin signed in.");
        return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(AdminAuth.Scheme);
        return RedirectToAction(nameof(Login));
    }

    // ---- Dashboard and events ----------------------------------------------

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        IReadOnlyList<EventItem> events = Array.Empty<EventItem>();
        try
        {
            events = await _repository.ListEventsAsync(includeUnpublished: true, upcomingOnly: false, _clock.GetUtcNow(), ct);
        }
        catch (DatabaseNotConfiguredException)
        {
            // The dashboard still loads and shows the database warning.
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or TimeoutException)
        {
            _logger.LogError(ex, "Could not load events for the admin dashboard.");
        }

        return View(new AdminDashboardViewModel
        {
            Events = events,
            SmtpProblem = _smtp.CurrentValue.Problem,
            DatabaseState = _dbStatus.State,
            DatabaseMessage = _dbStatus.Message,
        });
    }

    [HttpGet("events/new")]
    public IActionResult NewEvent()
    {
        var start = _site.ToLocal(_clock.GetUtcNow()).Date.AddDays(14).AddHours(10);
        return View("EventForm", new AdminEventFormViewModel
        {
            Form = new EventForm { StartsAtLocal = start, EndsAtLocal = start.AddHours(3), Capacity = 50 },
        });
    }

    [HttpPost("events/new")]
    [EnableRateLimiting(RateLimitPolicies.AdminWrite)]
    public async Task<IActionResult> NewEvent([Bind(Prefix = "Form")] EventForm form, CancellationToken ct)
    {
        ValidateEventForm(form, registeredCount: 0);
        if (form.StartsAtLocal is { } start && _site.FromLocal(start) <= _clock.GetUtcNow())
            ModelState.AddModelError("Form.StartsAtLocal", "A new event has to start in the future.");
        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("EventForm", new AdminEventFormViewModel { Form = form });
        }

        var id = await _repository.CreateEventAsync(ToEvent(form, 0), ct);
        TempData.Set(FlashKind.Success, form.IsPublished
            ? "Event created. It is now listed on the public events page."
            : "Event created as a draft. Tick Published when it should appear on the site.");
        return RedirectToAction(nameof(Registrations), new { id });
    }

    [HttpGet("events/{id:int}/edit")]
    public async Task<IActionResult> EditEvent(int id, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null) return NotFound();
        return View("EventForm", new AdminEventFormViewModel
        {
            EventId = id,
            RegisteredCount = ev.RegisteredCount,
            Form = new EventForm
            {
                Title = ev.Title,
                Description = ev.Description,
                Venue = ev.Venue,
                StartsAtLocal = _site.ToLocal(ev.StartsAt),
                EndsAtLocal = _site.ToLocal(ev.EndsAt),
                Capacity = ev.Capacity,
                IsPublished = ev.IsPublished,
            },
        });
    }

    [HttpPost("events/{id:int}/edit")]
    [EnableRateLimiting(RateLimitPolicies.AdminWrite)]
    public async Task<IActionResult> EditEvent(int id, [Bind(Prefix = "Form")] EventForm form, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null) return NotFound();

        ValidateEventForm(form, ev.RegisteredCount);
        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("EventForm", new AdminEventFormViewModel { EventId = id, Form = form, RegisteredCount = ev.RegisteredCount });
        }

        if (!await _repository.UpdateEventAsync(ToEvent(form, id), ct)) return NotFound();
        TempData.Set(FlashKind.Success, "Event saved.");
        return RedirectToAction(nameof(Registrations), new { id });
    }

    [HttpGet("events/{id:int}/delete")]
    public async Task<IActionResult> DeleteEvent(int id, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        return ev is null ? NotFound() : View(ev);
    }

    [HttpPost("events/{id:int}/delete")]
    [EnableRateLimiting(RateLimitPolicies.AdminWrite)]
    [ActionName("DeleteEvent")]
    public async Task<IActionResult> DeleteEventConfirmed(int id, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null || !await _repository.DeleteEventAsync(id, ct)) return NotFound();
        _logger.LogInformation("Admin deleted event {EventId} with {Count} registrations.", id, ev.RegisteredCount);
        TempData.Set(FlashKind.Success, ev.RegisteredCount == 0
            ? $"Deleted \"{ev.Title}\"."
            : $"Deleted \"{ev.Title}\" and its {ev.RegisteredCount} registration(s).");
        return RedirectToAction(nameof(Index));
    }

    // ---- Registrations -----------------------------------------------------

    [HttpGet("events/{id:int}/registrations")]
    public async Task<IActionResult> Registrations(int id, [FromQuery] string? q, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null) return NotFound();
        var search = CleanSearch(q);
        var list = await _repository.ListRegistrationsAsync(id, search, MaxListed, ct);
        return View(new AdminRegistrationsViewModel
        {
            Event = ev,
            Registrations = list,
            Search = search,
            SmtpProblem = _smtp.CurrentValue.Problem,
        });
    }

    [HttpGet("events/{id:int}/registrations.csv")]
    public async Task<IActionResult> ExportCsv(int id, [FromQuery] string? q, CancellationToken ct)
    {
        var ev = await _repository.GetEventAsync(id, ct);
        if (ev is null) return NotFound();
        var list = await _repository.ListRegistrationsAsync(id, CleanSearch(q), MaxListed, ct);
        var csv = CsvExporter.Export(list, _site);
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        Response.Headers.CacheControl = "no-store";
        return File(bytes, "text/csv; charset=utf-8", $"event-{id}-registrations.csv");
    }

    [HttpPost("registrations/{registrationId:long}/resend")]
    [EnableRateLimiting(RateLimitPolicies.AdminWrite)]
    public async Task<IActionResult> Resend(long registrationId, CancellationToken ct)
    {
        var registration = await _repository.GetRegistrationAsync(registrationId, ct);
        if (registration is null) return NotFound();

        if (_emailQueue.TryEnqueue(new EmailJob(registrationId)))
            TempData.Set(FlashKind.Success, _smtp.CurrentValue.IsConfigured
                ? $"Confirmation email queued for {registration.Email}. Check the email log for the result."
                : $"Email is not set up, so nothing was sent to {registration.Email}; the email log records it as skipped.");
        else
            TempData.Set(FlashKind.Warning, "The email queue is full; try again in a minute.");
        return RedirectToAction(nameof(Registrations), new { id = registration.EventId });
    }

    [HttpPost("registrations/{registrationId:long}/delete")]
    [EnableRateLimiting(RateLimitPolicies.AdminWrite)]
    public async Task<IActionResult> DeleteRegistration(long registrationId, CancellationToken ct)
    {
        var registration = await _repository.GetRegistrationAsync(registrationId, ct);
        if (registration is null || !await _repository.DeleteRegistrationAsync(registrationId, ct)) return NotFound();
        _logger.LogInformation("Admin removed registration {RegistrationId}.", registrationId);
        TempData.Set(FlashKind.Success, $"Removed {registration.Name} ({registration.Email}); their seat is free again.");
        return RedirectToAction(nameof(Registrations), new { id = registration.EventId });
    }

    // ---- Messages and email log --------------------------------------------

    [HttpGet("messages")]
    public async Task<IActionResult> Messages(CancellationToken ct) =>
        View(await _repository.ListContactMessagesAsync(500, ct));

    [HttpGet("email-log")]
    public async Task<IActionResult> EmailLog(CancellationToken ct)
    {
        ViewData["SmtpProblem"] = _smtp.CurrentValue.Problem;
        return View(await _repository.ListEmailLogAsync(500, ct));
    }

    // ---- Helpers -----------------------------------------------------------

    private static string? CleanSearch(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return null;
        var clean = new string(q.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > MaxSearchLength ? clean[..MaxSearchLength] : clean;
    }

    private void ValidateEventForm(EventForm form, int registeredCount)
    {
        if (form.StartsAtLocal is { } s && form.EndsAtLocal is { } e && e <= s)
            ModelState.AddModelError("Form.EndsAtLocal", "The event must end after it starts.");
        if (form.Capacity is { } cap && cap < registeredCount)
            ModelState.AddModelError("Form.Capacity", $"Capacity can't be lower than the {registeredCount} people already registered.");
    }

    private EventItem ToEvent(EventForm form, int id) => new()
    {
        Id = id,
        Title = form.Title.Trim(),
        Description = form.Description.Trim(),
        Venue = form.Venue.Trim(),
        StartsAt = _site.FromLocal(form.StartsAtLocal!.Value),
        EndsAt = _site.FromLocal(form.EndsAtLocal!.Value),
        Capacity = form.Capacity!.Value,
        IsPublished = form.IsPublished,
    };
}
