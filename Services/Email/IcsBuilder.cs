using System.Globalization;
using System.Text;
using EventRegistration.Models;

namespace EventRegistration.Services.Email;

/// <summary>Builds an RFC 5545 calendar file (one VEVENT, times in UTC, CRLF, folded at 75 octets).</summary>
public static class IcsBuilder
{
    public static string Build(EventItem ev, Registration registration, SiteOptions site, DateTimeOffset stamp, string? eventUrl)
    {
        var description = ev.Description + "\n\nRegistered as: " + registration.Name + " <" + registration.Email + ">";
        if (eventUrl is not null) description += "\nEvent page: " + eventUrl;

        var lines = new List<string>
        {
            "BEGIN:VCALENDAR",
            "VERSION:2.0",
            "PRODID:-//EventRegistration//Event Registration//EN",
            "CALSCALE:GREGORIAN",
            "METHOD:PUBLISH",
            "BEGIN:VEVENT",
            $"UID:event-{ev.Id}-registration-{registration.Id}@{site.HostForIds()}",
            "DTSTAMP:" + FormatUtc(stamp),
            "DTSTART:" + FormatUtc(ev.StartsAt),
            "DTEND:" + FormatUtc(ev.EndsAt),
            "SUMMARY:" + EscapeText(ev.Title),
            "LOCATION:" + EscapeText(ev.Venue),
            "DESCRIPTION:" + EscapeText(description),
        };
        if (eventUrl is not null && Uri.TryCreate(eventUrl, UriKind.Absolute, out _))
            lines.Add("URL:" + eventUrl);
        lines.Add("STATUS:CONFIRMED");
        lines.Add("TRANSP:OPAQUE");
        lines.Add("END:VEVENT");
        lines.Add("END:VCALENDAR");

        var sb = new StringBuilder();
        foreach (var line in lines) sb.Append(Fold(line)).Append("\r\n");
        return sb.ToString();
    }

    public static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>TEXT escaping from RFC 5545 3.3.11; control characters are dropped.</summary>
    public static string EscapeText(string value)
    {
        var sb = new StringBuilder(value.Length + 16);
        var normalized = value.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (var c in normalized)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case ';': sb.Append("\\;"); break;
                case ',': sb.Append("\\,"); break;
                case '\n': sb.Append("\\n"); break;
                default:
                    if (!char.IsControl(c)) sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Folds a content line so no physical line exceeds 75 UTF-8 octets.</summary>
    public static string Fold(string line)
    {
        const int limit = 75;
        if (Encoding.UTF8.GetByteCount(line) <= limit) return line;

        var sb = new StringBuilder();
        var count = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (count + size > limit)
            {
                sb.Append("\r\n ");
                count = 1; // the leading space
            }
            sb.Append(rune.ToString());
            count += size;
        }
        return sb.ToString();
    }
}
