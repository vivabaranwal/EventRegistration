using System.Collections.Concurrent;
using EventRegistration.Services.Email;
using MimeKit;

namespace EventRegistration.Tests.Fakes;

/// <summary>Records messages instead of sending them. No network.</summary>
public sealed class FakeEmailSender : IEmailSender
{
    public ConcurrentQueue<MimeMessage> Sent { get; } = new();
    public int FailuresBeforeSuccess { get; set; }
    public int Calls;

    public Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        var call = Interlocked.Increment(ref Calls);
        if (call <= FailuresBeforeSuccess)
            throw new IOException("SMTP server unavailable (simulated)");
        Sent.Enqueue(message);
        return Task.CompletedTask;
    }
}

public sealed class ManualTimeProvider : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}
