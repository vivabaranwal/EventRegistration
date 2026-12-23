using System.Threading.Channels;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace EventRegistration.Services.Email;

public interface IEmailSender
{
    Task SendAsync(MimeMessage message, CancellationToken ct);
}

/// <summary>Sends through any SMTP server (Brevo, Gmail...). Same code for every provider.</summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private readonly IOptionsMonitor<SmtpOptions> _options;

    public SmtpEmailSender(IOptionsMonitor<SmtpOptions> options) => _options = options;

    public async Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        var o = _options.CurrentValue;
        if (!o.IsConfigured) throw new InvalidOperationException(o.Problem);

        using var client = new SmtpClient { Timeout = 20_000 };
        await client.ConnectAsync(o.Host!.Trim(), o.Port, ResolveSecurity(o), ct);
        if (!string.IsNullOrWhiteSpace(o.User))
            await client.AuthenticateAsync(o.User.Trim(), o.Password ?? string.Empty, ct);
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }

    public static SecureSocketOptions ResolveSecurity(SmtpOptions o) => o.Security?.Trim().ToLowerInvariant() switch
    {
        "ssl" or "tls" => SecureSocketOptions.SslOnConnect,
        "starttls" => SecureSocketOptions.StartTls,
        "none" => SecureSocketOptions.None,
        _ => o.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
    };
}

public sealed record EmailJob(long RegistrationId);

/// <summary>In-memory queue between the web requests and the background sender.</summary>
public sealed class EmailQueue
{
    private readonly Channel<EmailJob> _channel = Channel.CreateBounded<EmailJob>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public bool TryEnqueue(EmailJob job) => _channel.Writer.TryWrite(job);

    public ChannelReader<EmailJob> Reader => _channel.Reader;
}

public sealed class EmailRetryOptions
{
    /// <summary>Wait before each retry. Three entries = three retries after the first try.</summary>
    public TimeSpan[] Delays { get; set; } = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) };
}
