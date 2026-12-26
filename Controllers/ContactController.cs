using EventRegistration.Data;
using EventRegistration.Infrastructure;
using EventRegistration.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EventRegistration.Controllers;

public class ContactController : Controller
{
    private readonly IEventRepository _repository;
    private readonly ILogger<ContactController> _logger;

    public ContactController(IEventRepository repository, ILogger<ContactController> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Index() => View(new ContactForm());

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.Contact)]
    public async Task<IActionResult> Index(ContactForm form, CancellationToken ct)
    {
        const string thanks = "Thanks, your message has been sent. We'll reply to the email address you gave.";
        if (!string.IsNullOrEmpty(form.Website))
        {
            _logger.LogWarning("Honeypot triggered on contact form.");
            TempData.Set(FlashKind.Success, thanks);
            return RedirectToAction(nameof(Index));
        }

        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View(form);
        }

        await _repository.AddContactMessageAsync(new ContactMessage
        {
            Name = form.Name.Trim(),
            Email = form.Email.Trim(),
            Message = form.Message.Trim(),
        }, ct);

        TempData.Set(FlashKind.Success, thanks);
        return RedirectToAction(nameof(Index));
    }
}
