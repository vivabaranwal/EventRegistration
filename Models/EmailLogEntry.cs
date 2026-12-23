namespace EventRegistration.Models;

public class EmailLogEntry
{
    public long Id { get; set; }
    public long? RegistrationId { get; set; }
    public string Recipient { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    /// <summary>sent, failed or skipped.</summary>
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
