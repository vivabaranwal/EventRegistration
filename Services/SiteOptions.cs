using System.Globalization;

namespace EventRegistration.Services;

/// <summary>Non-secret site settings, read from env vars.</summary>
public sealed class SiteOptions
{
    public string SiteName { get; init; } = "Founders Club Events";
    /// <summary>Public URL used in email links and calendar UIDs. Never taken from the request.</summary>
    public string? PublicBaseUrl { get; init; }
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;
    public string TimeZoneId { get; init; } = "UTC";

    /// <summary>Shown in the footer and on the contact page. Each is hidden when empty.</summary>
    public string? ContactEmail { get; init; }
    public string? ContactPhone { get; init; }
    public string? ContactAddress { get; init; }

    public const string DefaultContactEmail = "foundersclub@gmail.com";
    public const string DefaultContactPhone = "+91 8303459955";
    public const string DefaultContactAddress = "BEL Block, DEI";

    public static SiteOptions FromConfiguration(IConfiguration config, ILogger? logger = null)
    {
        var tzId = config["EVENT_TIMEZONE"];
        if (string.IsNullOrWhiteSpace(tzId)) tzId = "Asia/Kolkata";
        TimeZoneInfo tz;
        try
        {
            tz = TimeZoneInfo.FindSystemTimeZoneById(tzId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            logger?.LogWarning("EVENT_TIMEZONE '{TimeZone}' is unknown; using UTC.", tzId);
            tz = TimeZoneInfo.Utc;
            tzId = "UTC";
        }

        var baseUrl = config["PUBLIC_BASE_URL"];
        if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = config["RENDER_EXTERNAL_URL"]; // set by Render
        if (!string.IsNullOrWhiteSpace(baseUrl) &&
            (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var parsed) || parsed.Scheme is not ("https" or "http")))
        {
            logger?.LogWarning("PUBLIC_BASE_URL is not an http(s) URL; ignoring it.");
            baseUrl = null;
        }

        var name = config["SITE_NAME"];
        return new SiteOptions
        {
            SiteName = string.IsNullOrWhiteSpace(name) ? "Founders Club Events" : name.Trim(),
            PublicBaseUrl = baseUrl?.Trim().TrimEnd('/'),
            TimeZone = tz,
            TimeZoneId = tzId,
            ContactEmail = Contact(config["CONTACT_EMAIL"], DefaultContactEmail),
            ContactPhone = Contact(config["CONTACT_PHONE"], DefaultContactPhone),
            ContactAddress = Contact(config["CONTACT_ADDRESS"], DefaultContactAddress),
        };
    }

    /// <summary>Unset uses the default; set to "-" (or "none") to hide the line.</summary>
    private static string? Contact(string? value, string fallback)
    {
        if (value is null) return fallback;
        var trimmed = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return trimmed.Length == 0 || trimmed is "-" || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase)
            ? null
            : trimmed;
    }

    public DateTime ToLocal(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, TimeZone).DateTime;

    public DateTimeOffset FromLocal(DateTime local)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(unspecified, TimeZone), TimeSpan.Zero);
    }

    public string Format(DateTimeOffset value)
    {
        var local = TimeZoneInfo.ConvertTime(value, TimeZone);
        var offset = local.Offset;
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        return local.ToString("ddd d MMM yyyy, h:mm tt", CultureInfo.InvariantCulture) +
               $" (GMT{sign}{offset:hh\\:mm})";
    }

    /// <summary>"Sat 14 Mar" style day label for event cards.</summary>
    public string FormatDay(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TimeZone).ToString("ddd d MMM", CultureInfo.InvariantCulture);

    public string FormatMonth(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TimeZone).ToString("MMM", CultureInfo.InvariantCulture).ToUpperInvariant();

    public string FormatDayOfMonth(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TimeZone).Day.ToString(CultureInfo.InvariantCulture);

    public string FormatTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, TimeZone).ToString("h:mm tt", CultureInfo.InvariantCulture);

    public string FormatRange(DateTimeOffset start, DateTimeOffset end)
    {
        var s = TimeZoneInfo.ConvertTime(start, TimeZone);
        var e = TimeZoneInfo.ConvertTime(end, TimeZone);
        return s.Date == e.Date ? $"{Format(start)} to {FormatTime(end)}" : $"{Format(start)} to {Format(end)}";
    }

    public string HostForIds()
    {
        if (PublicBaseUrl is not null && Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var uri))
            return uri.Host;
        return "event-registration.local";
    }
}
