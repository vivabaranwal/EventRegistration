using EventRegistration.Data;
using EventRegistration.Models;
using Microsoft.Extensions.Options;

namespace EventRegistration.Services.Email;

/// <summary>Sends one confirmation (first try + 3 retries) and writes the outcome to email_log.</summary>
public sealed class EmailDispatcher
{
    private readonly IEventRepository _repository;
    private readonly IEmailSender _sender;
    private readonly EmailComposer _composer;
    private readonly IOptionsMonitor<SmtpOptions> _smtp;
    private readonly EmailRetryOptions _retry;
    private readonly TimeProvider _clock;
    private readonly ILogger<EmailDispatcher> _logger;

    public EmailDispatcher(IEventRepository repository, IEmailSender sender, EmailComposer composer,
        IOptionsMonitor<SmtpOptions> smtp, IOptions<EmailRetryOptions> retry, TimeProvider clock, ILogger<EmailDispatcher> logger)
    {
        _repository = repository;
        _sender = sender;
        _composer = composer;
        _smtp = smtp;
        _retry = retry.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<EmailLogEntry?> ProcessAsync(EmailJob job, CancellationToken ct)
    {
        var registration = await _repository.GetRegistrationAsync(job.RegistrationId, ct);
        if (registration is null) return null;
        var ev = await _repository.GetEventAsync(registration.EventId, ct);
        if (ev is null) return null;

        var entry = new EmailLogEntry
        {
            RegistrationId = registration.Id,
            Recipient = registration.Email,
            Subject = EmailComposer.SubjectFor(ev),
        };

        var smtp = _smtp.CurrentValue;
        if (!smtp.IsConfigured)
        {
            entry.Status = "skipped";
            entry.Error = smtp.Problem;
            await WriteLogAsync(entry, ct);
            return entry;
        }

        var message = _composer.Compose(ev, registration, smtp, _clock.GetUtcNow());
        var maxAttempts = _retry.Delays.Length + 1;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            entry.Attempts = attempt;
            try
            {
                await _sender.SendAsync(message, ct);
                entry.Status = "sent";
                entry.Error = null;
                _logger.LogInformation("Confirmation email sent for registration {RegistrationId} (attempt {Attempt}).", registration.Id, attempt);
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                entry.Status = "failed";
                entry.Error = EmailComposer.OneLine($"{ex.GetType().Name}: {ex.Message}", 500);
                _logger.LogWarning(ex, "Email attempt {Attempt}/{Max} failed for registration {RegistrationId}.", attempt, maxAttempts, registration.Id);
                if (attempt < maxAttempts)
                    await Task.Delay(_retry.Delays[attempt - 1], _clock, ct);
            }
        }

        await WriteLogAsync(entry, ct);
        return entry;
    }

    private async Task WriteLogAsync(EmailLogEntry entry, CancellationToken ct)
    {
        try
        {
            await _repository.AddEmailLogAsync(entry, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not write email_log for registration {RegistrationId}.", entry.RegistrationId);
        }
    }
}

/// <summary>Reads the queue and sends emails one at a time. A failure never touches the saved registration.</summary>
public sealed class EmailBackgroundService : BackgroundService
{
    private readonly EmailQueue _queue;
    private readonly EmailDispatcher _dispatcher;
    private readonly ILogger<EmailBackgroundService> _logger;

    public EmailBackgroundService(EmailQueue queue, EmailDispatcher dispatcher, ILogger<EmailBackgroundService> logger)
    {
        _queue = queue;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await _dispatcher.ProcessAsync(job, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Email job for registration {RegistrationId} crashed.", job.RegistrationId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
