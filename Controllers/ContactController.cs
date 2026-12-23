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
    public IActionResult Index()
    {
        ViewBag.SuccessMessage = TempData["ContactSuccess"] as string;
        return View(new ContactForm());
    }

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.Contact)]
    public async Task<IActionResult> Index(ContactForm form, CancellationToken ct)
    {
        const string thanks = "Thank you for your message! We'll get back to you soon.";
        if (!string.IsNullOrEmpty(form.Website))
        {
            _logger.LogWarning("Honeypot triggered on contact form.");
            TempData["ContactSuccess"] = thanks;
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

        TempData["ContactSuccess"] = thanks;
        return RedirectToAction(nameof(Index));
    }
}
