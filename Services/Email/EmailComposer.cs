using System.Net;
using System.Text;
using EventRegistration.Models;
using MimeKit;

namespace EventRegistration.Services.Email;

/// <summary>Builds the confirmation email: plain text + HTML + invite.ics. Every user value is HTML-escaped.</summary>
public sealed class EmailComposer
{
    private readonly SiteOptions _site;

    public EmailComposer(SiteOptions site) => _site = site;

    public static string SubjectFor(EventItem ev) => OneLine("Registration confirmed: " + ev.Title, 250);

    public MimeMessage Compose(EventItem ev, Registration registration, SmtpOptions smtp, DateTimeOffset now)
    {
        var fromName = string.IsNullOrWhiteSpace(smtp.FromName) ? _site.SiteName : smtp.FromName!;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(OneLine(fromName, 100), smtp.From!.Trim()));
        message.To.Add(new MailboxAddress(OneLine(registration.Name, 100), registration.Email));
        message.Subject = SubjectFor(ev);

        var eventUrl = _site.PublicBaseUrl is null ? null : $"{_site.PublicBaseUrl}/events/{ev.Id}";
        var when = _site.FormatRange(ev.StartsAt, ev.EndsAt);

        var builder = new BodyBuilder
        {
            TextBody = BuildText(ev, registration, when, eventUrl),
            HtmlBody = BuildHtml(ev, registration, when, eventUrl),
        };

        var ics = IcsBuilder.Build(ev, registration, _site, now, eventUrl);
        var calendarType = new ContentType("text", "calendar") { Charset = "utf-8" };
        calendarType.Parameters.Add("method", "PUBLISH");
        builder.Attachments.Add("invite.ics", Encoding.UTF8.GetBytes(ics), calendarType);

        message.Body = builder.ToMessageBody();
        return message;
    }

    private string BuildText(EventItem ev, Registration r, string when, string? url)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Hi {r.Name},");
        sb.AppendLine();
        sb.AppendLine($"You're registered for {ev.Title}.");
        sb.AppendLine();
        sb.AppendLine($"When:  {when}");
        sb.AppendLine($"Where: {ev.Venue}");
        sb.AppendLine();
        sb.AppendLine(ev.Description);
        sb.AppendLine();
        sb.AppendLine("Your details:");
        sb.AppendLine($"  Name: {r.Name}");
        sb.AppendLine($"  Email: {r.Email}");
        sb.AppendLine($"  Phone: {r.PhoneNumber}");
        sb.AppendLine($"  College: {r.College}");
        sb.AppendLine($"  Department: {r.Department}, year {r.Year}");
        sb.AppendLine();
        sb.AppendLine("The attached invite.ics adds the event to your calendar.");
        if (url is not null) sb.AppendLine($"Event page: {url}");
        sb.AppendLine();
        sb.AppendLine($"See you there,\n{_site.SiteName}");
        return sb.ToString();
    }

    private string BuildHtml(EventItem ev, Registration r, string when, string? url)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var description = E(ev.Description).Replace("\r\n", "\n").Replace("\n", "<br>");
        var link = url is null ? string.Empty
            : $"<p><a href=\"{E(url)}\" style=\"color:#00cc6a\">View the event page</a></p>";

        return $"""
<!DOCTYPE html>
<html><body style="margin:0;background:#0a0a0a;font-family:Segoe UI,Arial,sans-serif;color:#ffffff">
<div style="max-width:600px;margin:0 auto;padding:24px">
  <h1 style="color:#00ff88;font-size:22px">You're registered!</h1>
  <p>Hi {E(r.Name)},</p>
  <p>Your seat for <strong>{E(ev.Title)}</strong> is confirmed.</p>
  <table style="border-collapse:collapse;margin:16px 0;color:#ffffff">
    <tr><td style="padding:4px 12px 4px 0;color:#b0b0b0">When</td><td>{E(when)}</td></tr>
    <tr><td style="padding:4px 12px 4px 0;color:#b0b0b0">Where</td><td>{E(ev.Venue)}</td></tr>
  </table>
  <p style="color:#b0b0b0">{description}</p>
  <h2 style="font-size:16px;color:#00ff88">Your details</h2>
  <p>{E(r.Name)}<br>{E(r.Email)}<br>{E(r.PhoneNumber)}<br>{E(r.College)}<br>{E(r.Department)}, year {r.Year}</p>
  <p>Open the attached <strong>invite.ics</strong> to add the event to your calendar.</p>
  {link}
  <p style="color:#808080">See you there,<br>{E(_site.SiteName)}</p>
</div>
</body></html>
""";
    }

    /// <summary>Header-safe text: no control characters (so no CR/LF header injection), trimmed and capped.</summary>
    public static string OneLine(string value, int max)
    {
        var clean = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length <= max ? clean : clean[..max];
    }
}
