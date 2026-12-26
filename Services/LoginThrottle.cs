using System.Collections.Concurrent;

namespace EventRegistration.Services;

/// <summary>
/// Temporary per-IP lockout for the admin login: after MaxFailures wrong passwords within
/// the window, that IP cannot try again until the lockout ends. In memory; resets on restart.
/// </summary>
public sealed class LoginThrottle
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    private sealed class Entry
    {
        public int Failures;
        public DateTimeOffset FirstFailure;
        public DateTimeOffset? LockedUntil;
    }

    private readonly ConcurrentDictionary<string, Entry> _entries = new();
    private readonly TimeProvider _clock;

    public LoginThrottle(TimeProvider clock) => _clock = clock;

    public bool IsLockedOut(string key, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        if (!_entries.TryGetValue(key, out var entry)) return false;
        lock (entry)
        {
            var now = _clock.GetUtcNow();
            if (entry.LockedUntil is { } until && until > now)
            {
                remaining = until - now;
                return true;
            }
            return false;
        }
    }

    public void RecordFailure(string key)
    {
        var now = _clock.GetUtcNow();
        Prune(now);
        var entry = _entries.GetOrAdd(key, _ => new Entry { FirstFailure = now });
        lock (entry)
        {
            if (entry.LockedUntil is { } until && until <= now)
            {
                entry.LockedUntil = null;
                entry.Failures = 0;
                entry.FirstFailure = now;
            }
            if (now - entry.FirstFailure > Window)
            {
                entry.Failures = 0;
                entry.FirstFailure = now;
            }
            entry.Failures++;
            if (entry.Failures >= MaxFailures)
                entry.LockedUntil = now + Lockout;
        }
    }

    public void RecordSuccess(string key) => _entries.TryRemove(key, out _);

    private void Prune(DateTimeOffset now)
    {
        if (_entries.Count < 10_000) return;
        foreach (var (key, entry) in _entries)
        {
            if ((entry.LockedUntil ?? entry.FirstFailure + Window) < now)
                _entries.TryRemove(key, out _);
        }
    }
}
