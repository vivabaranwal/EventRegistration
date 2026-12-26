using MimeKit;

namespace EventRegistration.Services.Email;

/// <summary>Bound from the Smtp section: Smtp__Host, Smtp__Port, Smtp__User, Smtp__Password, Smtp__From, Smtp__FromName.</summary>
public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? User { get; set; }
    public string? Password { get; set; }
    public string? From { get; set; }
    public string? FromName { get; set; }
    /// <summary>auto (465 = implicit TLS, anything else = STARTTLS required), starttls, ssl, or none (local test servers only).</summary>
    public string Security { get; set; } = "auto";

    public bool IsConfigured => Problem is null;

    /// <summary>Why email is off, or null when it is configured. Never contains a secret.</summary>
    public string? Problem
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Host)) return "SMTP is not configured: set Smtp__Host, Smtp__Port, Smtp__User, Smtp__Password and Smtp__From.";
            if (string.IsNullOrWhiteSpace(From)) return "SMTP is not configured: Smtp__From (the sender address) is missing.";
            if (!MailboxAddress.TryParse(From.Trim(), out _)) return "SMTP is not configured: Smtp__From is not a valid email address.";
            if (!string.IsNullOrWhiteSpace(User) && string.IsNullOrEmpty(Password)) return "SMTP is not configured: Smtp__Password is missing.";
            if (Port is <= 0 or > 65535) return "SMTP is not configured: Smtp__Port is not a valid port.";
            return null;
        }
    }
}
