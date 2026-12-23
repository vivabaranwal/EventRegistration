using EventRegistration.Services;
using EventRegistration.Tests.Fakes;

namespace EventRegistration.Tests;

public class RegistrationServiceTests
{
    private readonly ManualTimeProvider _clock = new();
    private readonly InMemoryEventRepository _repo = new();
    private RegistrationService Service => new(_repo, _clock);

    [Fact]
    public async Task Registers_when_seats_are_free()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 10);
        var result = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm());
        Assert.True(result.Success);
        Assert.Single(_repo.Registrations);
        Assert.Equal("asha@example.com", _repo.Registrations[0].Email);
    }

    [Fact]
    public async Task Refuses_duplicate_email_case_insensitively()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 10);
        Assert.True((await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("asha@example.com"))).Success);

        var second = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("  ASHA@Example.com "));
        Assert.Equal(RegisterOutcome.Duplicate, second.Outcome);
        Assert.Equal(RegistrationService.DuplicateMessage, second.Message);
        Assert.Single(_repo.Registrations);
    }

    [Fact]
    public async Task Same_email_can_register_for_a_different_event()
    {
        var a = _repo.Seed("A", _clock.Now.AddDays(7), capacity: 10);
        var b = _repo.Seed("B", _clock.Now.AddDays(8), capacity: 10);
        Assert.True((await Service.RegisterAsync(a.Id, RegistrationValidationTests.ValidForm())).Success);
        Assert.True((await Service.RegisterAsync(b.Id, RegistrationValidationTests.ValidForm())).Success);
    }

    [Fact]
    public async Task Refuses_when_event_is_full()
    {
        var ev = _repo.Seed("Tiny", _clock.Now.AddDays(7), capacity: 1);
        Assert.True((await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("one@example.com"))).Success);

        var result = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("two@example.com"));
        Assert.Equal(RegisterOutcome.Full, result.Outcome);
        Assert.Contains("Registrations closed", result.Message);
        Assert.Single(_repo.Registrations);
    }

    [Fact]
    public async Task Never_overbooks_under_concurrent_registrations()
    {
        var ev = _repo.Seed("Race", _clock.Now.AddDays(7), capacity: 5);
        var tasks = Enumerable.Range(0, 40)
            .Select(i => Task.Run(() => Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm($"p{i}@example.com"))));
        var results = await Task.WhenAll(tasks);

        Assert.Equal(5, results.Count(r => r.Success));
        Assert.All(results.Where(r => !r.Success), r => Assert.Equal(RegisterOutcome.Full, r.Outcome));
        Assert.Equal(5, _repo.Registrations.Count);
    }

    [Fact]
    public async Task Refuses_events_that_already_started()
    {
        var ev = _repo.Seed("Past", _clock.Now.AddHours(-1), capacity: 10);
        var result = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm());
        Assert.Equal(RegisterOutcome.Closed, result.Outcome);
    }

    [Fact]
    public async Task Unknown_or_hidden_event_is_not_found()
    {
        var hidden = _repo.Seed("Hidden", _clock.Now.AddDays(3), capacity: 10, published: false);
        Assert.Equal(RegisterOutcome.EventNotFound, (await Service.RegisterAsync(999, RegistrationValidationTests.ValidForm())).Outcome);
        Assert.Equal(RegisterOutcome.EventNotFound, (await Service.RegisterAsync(hidden.Id, RegistrationValidationTests.ValidForm())).Outcome);
    }

    [Fact]
    public async Task Invalid_input_is_refused_before_touching_the_database()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 10);
        var form = RegistrationValidationTests.ValidForm();
        form.Year = 9;
        Assert.Equal(RegisterOutcome.Invalid, (await Service.RegisterAsync(ev.Id, form)).Outcome);
        Assert.Empty(_repo.Registrations);
    }
}
