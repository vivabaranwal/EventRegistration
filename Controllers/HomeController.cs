using System.Diagnostics;
using EventRegistration.Data;
using EventRegistration.Models;
using Microsoft.AspNetCore.Mvc;

namespace EventRegistration.Controllers;

public class HomeController : Controller
{
    private readonly IEventRepository _repository;
    private readonly TimeProvider _clock;

    public HomeController(IEventRepository repository, TimeProvider clock)
    {
        _repository = repository;
        _clock = clock;
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var events = await _repository.ListEventsAsync(includeUnpublished: false, upcomingOnly: true, _clock.GetUtcNow(), ct);
        return View(events);
    }

    public IActionResult Privacy() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    [IgnoreAntiforgeryToken]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });

    [Route("Home/Status/{code:int}")]
    [IgnoreAntiforgeryToken]
    public IActionResult Status(int code)
    {
        ViewData["Code"] = code;
        ViewData["Message"] = code switch
        {
            400 => "That request didn't look right. Please go back and try again.",
            401 or 403 => "You don't have access to that page.",
            404 => "We couldn't find that page.",
            405 => "That action isn't allowed here.",
            413 => "That request was too large.",
            _ => "Something went wrong.",
        };
        return View();
    }
}
