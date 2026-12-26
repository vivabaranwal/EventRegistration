using EventRegistration.Models;

namespace EventRegistration.Infrastructure;

/// <summary>One place for how an event's status reads and looks, on public and admin pages.</summary>
public static class EventStatusDisplay
{
    public static string Label(EventItem ev, EventStatus status) => status switch
    {
        EventStatus.Open => ev.SeatsLeft == 1 ? "1 seat left" : $"{ev.SeatsLeft} seats left",
        EventStatus.Full => "Full",
        EventStatus.Started => "Registrations closed",
        _ => "Draft",
    };

    public static string AdminLabel(EventStatus status) => status switch
    {
        EventStatus.Open => "Open",
        EventStatus.Full => "Full",
        EventStatus.Started => "Started / past",
        _ => "Draft (hidden)",
    };

    public static string Badge(EventStatus status) => status switch
    {
        EventStatus.Open => "badge-open",
        EventStatus.Full => "badge-full",
        EventStatus.Started => "badge-closed",
        _ => "badge-draft",
    };

    /// <summary>Why the form is closed, in one sentence for visitors.</summary>
    public static string ClosedReason(EventStatus status) => status switch
    {
        EventStatus.Full => "Registrations closed: this event is full.",
        EventStatus.Started => "Registrations closed: this event has already started.",
        _ => "Registrations closed for this event.",
    };
}
