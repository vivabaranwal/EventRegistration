namespace EventRegistration.Data;

public enum DatabaseState
{
    NotConfigured,
    Initializing,
    Ready,
    Error
}

/// <summary>What /health and the admin page report about the database. Thread-safe.</summary>
public sealed class DatabaseStatus
{
    private readonly object _gate = new();

    public DatabaseState State { get; private set; } = DatabaseState.NotConfigured;
    public string Message { get; private set; } = "Set DATABASE_URL or ConnectionStrings__DefaultConnection.";
    public DateTimeOffset? LastChangedAt { get; private set; }

    public void Set(DatabaseState state, string message)
    {
        lock (_gate)
        {
            State = state;
            Message = message;
            LastChangedAt = DateTimeOffset.UtcNow;
        }
    }
}
