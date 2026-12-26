using System.Text;
using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Services.Email;

namespace EventRegistration.Tests;

public class IcsBuilderTests
{
    internal static EventItem SampleEvent() => new()
    {
        Id = 7,
        Title = "Hack, Learn; Build",
        Description = "Bring a laptop.\nFood provided, prizes too.",
        Venue = "BEL Block, Hall 2",
        StartsAt = new DateTimeOffset(2030, 3, 10, 4, 30, 0, TimeSpan.Zero),
        EndsAt = new DateTimeOffset(2030, 3, 10, 7, 30, 0, TimeSpan.Zero),
        Capacity = 50,
    };

    internal static Registration SampleRegistration() => new()
    {
        Id = 42, EventId = 7, Name = "Asha Rao", Email = "asha@example.com",
        PhoneNumber = "+91 98765 43210", College = "DEI", Department = "CSE", Year = 2,
    };

    private static readonly SiteOptions Site = new() { PublicBaseUrl = "https://events.example.org", SiteName = "Club" };

    private static string Build() =>
        IcsBuilder.Build(SampleEvent(), SampleRegistration(), Site, new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), "https://events.example.org/events/7");

    [Fact]
    public void Has_calendar_structure_and_utc_times()
    {
        var ics = Build();
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", ics);
        Assert.EndsWith("END:VCALENDAR\r\n", ics);
        Assert.Contains("\r\nVERSION:2.0\r\n", ics);
        Assert.Contains("\r\nMETHOD:PUBLISH\r\n", ics);
        Assert.Contains("\r\nBEGIN:VEVENT\r\n", ics);
        Assert.Contains("\r\nDTSTART:20300310T043000Z\r\n", ics);
        Assert.Contains("\r\nDTEND:20300310T073000Z\r\n", ics);
        Assert.Contains("\r\nDTSTAMP:20300101T000000Z\r\n", ics);
        Assert.Contains("\r\nUID:event-7-registration-42@events.example.org\r\n", ics);
    }

    [Fact]
    public void Escapes_text_values()
    {
        var ics = Build();
        Assert.Contains("SUMMARY:Hack\\, Learn\\; Build\r\n", ics);
        Assert.Contains("LOCATION:BEL Block\\, Hall 2\r\n", ics);
        Assert.Equal("a\\\\b\\nc", IcsBuilder.EscapeText("a\\b\r\nc"));
    }

    [Fact]
    public void Uses_crlf_only_and_folds_at_75_octets()
    {
        var ics = Build();
        Assert.DoesNotContain("\n", ics.Replace("\r\n", ""));
        foreach (var line in ics.Split("\r\n"))
            Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, $"Line too long: {line}");
    }

    [Fact]
    public void Folding_keeps_multibyte_characters_whole_and_unfolds_back()
    {
        var original = "DESCRIPTION:" + string.Concat(Enumerable.Repeat("नमस्ते ", 30));
        var folded = IcsBuilder.Fold(original);
        foreach (var line in folded.Split("\r\n"))
            Assert.True(Encoding.UTF8.GetByteCount(line) <= 75);
        Assert.Equal(original, folded.Replace("\r\n ", ""));
    }
}
