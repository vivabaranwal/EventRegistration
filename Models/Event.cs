using System.ComponentModel.DataAnnotations;

namespace EventRegistration.Models;

public class EventItem
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Venue { get; set; } = string.Empty;
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public int Capacity { get; set; }
    public bool IsPublished { get; set; } = true;

    /// <summary>Filled in by list and detail queries.</summary>
    public int RegisteredCount { get; set; }

    public int SeatsLeft => Math.Max(0, Capacity - RegisteredCount);
}

public enum EventStatus
{
    Open,
    Full,
    Started,
    Unpublished
}

public static class EventRules
{
    public static EventStatus GetStatus(EventItem ev, DateTimeOffset now)
    {
        if (!ev.IsPublished) return EventStatus.Unpublished;
        if (ev.StartsAt <= now) return EventStatus.Started;
        if (ev.RegisteredCount >= ev.Capacity) return EventStatus.Full;
        return EventStatus.Open;
    }
}

/// <summary>Admin form for creating and editing an event. Times are in the site's time zone.</summary>
public class EventForm
{
    [Required, StringLength(150), SingleLine]
    public string Title { get; set; } = string.Empty;

    [Required, StringLength(4000), PlainText]
    public string Description { get; set; } = string.Empty;

    [Required, StringLength(200), SingleLine]
    public string Venue { get; set; } = string.Empty;

    [Required, Display(Name = "Starts at")]
    public DateTime? StartsAtLocal { get; set; }

    [Required, Display(Name = "Ends at")]
    public DateTime? EndsAtLocal { get; set; }

    [Required, Range(1, 100000)]
    public int? Capacity { get; set; }

    [Display(Name = "Published (visible on the site)")]
    public bool IsPublished { get; set; } = true;
}
