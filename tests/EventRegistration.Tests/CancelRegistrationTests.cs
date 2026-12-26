using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Tests.Fakes;

namespace EventRegistration.Tests;

public class CancelRegistrationTests
{
    private readonly ManualTimeProvider _clock = new();
    private readonly InMemoryEventRepository _repo = new();
    private RegistrationService Service => new(_repo, _clock);

    [Fact]
    public async Task Each_registration_gets_its_own_unguessable_code()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 10);
        var a = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("a@example.com"));
        var b = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("b@example.com"));

        Assert.True(ConfirmationCodes.LooksValid(a.Registration!.ConfirmationCode));
        Assert.Equal(22, a.Registration.ConfirmationCode.Length);
        Assert.NotEqual(a.Registration.ConfirmationCode, b.Registration!.ConfirmationCode);
        Assert.Equal("a@example.com", (await _repo.GetRegistrationByCodeAsync(a.Registration.ConfirmationCode))!.Email);
    }

    [Fact]
    public async Task Cancelling_frees_the_seat_for_someone_else()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 1);
        var first = await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("a@example.com"));
        Assert.Equal(RegisterOutcome.Full, (await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("b@example.com"))).Outcome);

        var cancel = await Service.CancelAsync(first.Registration!.ConfirmationCode);
        Assert.Equal(CancelOutcome.Cancelled, cancel.Outcome);
        Assert.Equal(ev.Id, cancel.Event!.Id);
        Assert.Empty(_repo.Registrations);

        Assert.True((await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm("b@example.com"))).Success);
    }

    [Fact]
    public async Task Cancelling_twice_reports_not_found()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 5);
        var code = (await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm())).Registration!.ConfirmationCode;
        Assert.Equal(CancelOutcome.Cancelled, (await Service.CancelAsync(code)).Outcome);
        Assert.Equal(CancelOutcome.NotFound, (await Service.CancelAsync(code)).Outcome);
    }

    [Fact]
    public async Task Cannot_cancel_once_the_event_has_started()
    {
        var ev = _repo.Seed("Workshop", _clock.Now.AddDays(1), capacity: 5);
        var code = (await Service.RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm())).Registration!.ConfirmationCode;
        _clock.Advance(TimeSpan.FromDays(1));

        var result = await Service.CancelAsync(code);
        Assert.Equal(CancelOutcome.Closed, result.Outcome);
        Assert.Equal(RegistrationService.CancelClosedMessage, result.Message);
        Assert.Single(_repo.Registrations);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("has spaces in it which are not allowed")]
    [InlineData("../../etc/passwd/aaaaaaaaaaaaaaaa")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Unknown_or_malformed_codes_are_not_found(string? code)
    {
        _repo.Seed("Workshop", _clock.Now.AddDays(7), capacity: 5);
        Assert.Equal(CancelOutcome.NotFound, (await Service.CancelAsync(code)).Outcome);
    }

    [Fact]
    public void Code_format_check_accepts_new_and_backfilled_codes()
    {
        Assert.True(ConfirmationCodes.LooksValid(ConfirmationCodes.New()));
        Assert.True(ConfirmationCodes.LooksValid(Guid.NewGuid().ToString("N"))); // what the schema upgrade writes
        Assert.False(ConfirmationCodes.LooksValid(new string('a', 33)));
        Assert.False(ConfirmationCodes.LooksValid("abc+def/ghi=jklmnopqrstu"));
    }
}
