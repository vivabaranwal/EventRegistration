using EventRegistration.Services;
using EventRegistration.Services.Email;
using EventRegistration.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EventRegistration.Tests;

public class EmailDispatcherTests
{
    private sealed class StaticOptions<T> : IOptionsMonitor<T>
    {
        public StaticOptions(T value) => CurrentValue = value;
        public T CurrentValue { get; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private static readonly SmtpOptions Configured = new()
    {
        Host = "smtp.example.org", Port = 2525, User = "u", Password = "placeholder", From = "events@example.org",
    };

    private static async Task<(InMemoryEventRepository Repo, long RegistrationId)> SeedAsync()
    {
        var repo = new InMemoryEventRepository();
        var ev = repo.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(5), 10);
        var result = await new RegistrationService(repo, TimeProvider.System).RegisterAsync(ev.Id, RegistrationValidationTests.ValidForm());
        return (repo, result.Registration!.Id);
    }

    private static EmailDispatcher Dispatcher(InMemoryEventRepository repo, FakeEmailSender sender, SmtpOptions smtp) =>
        new(repo, sender, new EmailComposer(new SiteOptions()), new StaticOptions<SmtpOptions>(smtp),
            Options.Create(new EmailRetryOptions { Delays = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero } }),
            TimeProvider.System, NullLogger<EmailDispatcher>.Instance);

    [Fact]
    public async Task Sends_and_logs_success()
    {
        var (repo, id) = await SeedAsync();
        var sender = new FakeEmailSender();
        await Dispatcher(repo, sender, Configured).ProcessAsync(new EmailJob(id), CancellationToken.None);

        Assert.Single(sender.Sent);
        var log = Assert.Single(repo.EmailLog);
        Assert.Equal("sent", log.Status);
        Assert.Equal(1, log.Attempts);
        Assert.Equal("asha@example.com", log.Recipient);
    }

    [Fact]
    public async Task Retries_three_times_then_succeeds()
    {
        var (repo, id) = await SeedAsync();
        var sender = new FakeEmailSender { FailuresBeforeSuccess = 3 };
        await Dispatcher(repo, sender, Configured).ProcessAsync(new EmailJob(id), CancellationToken.None);

        Assert.Equal(4, sender.Calls);
        var log = Assert.Single(repo.EmailLog);
        Assert.Equal("sent", log.Status);
        Assert.Equal(4, log.Attempts);
    }

    [Fact]
    public async Task Gives_up_after_retries_and_keeps_the_registration()
    {
        var (repo, id) = await SeedAsync();
        var sender = new FakeEmailSender { FailuresBeforeSuccess = 100 };
        await Dispatcher(repo, sender, Configured).ProcessAsync(new EmailJob(id), CancellationToken.None);

        Assert.Equal(4, sender.Calls);
        var log = Assert.Single(repo.EmailLog);
        Assert.Equal("failed", log.Status);
        Assert.Contains("simulated", log.Error);
        Assert.Single(repo.Registrations);
    }

    [Fact]
    public async Task Skips_and_logs_when_smtp_is_not_configured()
    {
        var (repo, id) = await SeedAsync();
        var sender = new FakeEmailSender();
        await Dispatcher(repo, sender, new SmtpOptions()).ProcessAsync(new EmailJob(id), CancellationToken.None);

        Assert.Equal(0, sender.Calls);
        Assert.Equal("skipped", Assert.Single(repo.EmailLog).Status);
    }
}
