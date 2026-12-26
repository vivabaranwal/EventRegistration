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
        var manageUrl = ManageUrl(registration);
        var when = _site.FormatRange(ev.StartsAt, ev.EndsAt);

        var builder = new BodyBuilder
        {
            TextBody = BuildText(ev, registration, when, eventUrl, manageUrl),
            HtmlBody = BuildHtml(ev, registration, when, eventUrl, manageUrl),
        };

        var ics = IcsBuilder.Build(ev, registration, _site, now, eventUrl);
        var calendarType = new ContentType("text", "calendar") { Charset = "utf-8" };
        calendarType.Parameters.Add("method", "PUBLISH");
        builder.Attachments.Add("invite.ics", Encoding.UTF8.GetBytes(ics), calendarType);

        message.Body = builder.ToMessageBody();
        return message;
    }

    /// <summary>The attendee's confirmation link, when the site knows its public address.</summary>
    public string? ManageUrl(Registration registration) =>
        _site.PublicBaseUrl is null || !ConfirmationCodes.LooksValid(registration.ConfirmationCode)
            ? null
            : $"{_site.PublicBaseUrl}/registrations/{registration.ConfirmationCode}";

    private string BuildText(EventItem ev, Registration r, string when, string? url, string? manageUrl)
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
        if (manageUrl is not null)
            sb.AppendLine($"View or cancel your registration: {manageUrl}");
        sb.AppendLine();
        sb.AppendLine($"See you there,\n{_site.SiteName}");
        return sb.ToString();
    }

    private string BuildHtml(EventItem ev, Registration r, string when, string? url, string? manageUrl)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var description = E(ev.Description).Replace("\r\n", "\n").Replace("\n", "<br>");
        var link = url is null ? string.Empty
            : $"<a href=\"{E(url)}\" style=\"color:#4f46e5\">View the event page</a>";
        var manage = manageUrl is null ? string.Empty
            : $"<p style=\"margin:20px 0\"><a href=\"{E(manageUrl)}\" style=\"display:inline-block;background:#4f46e5;color:#ffffff;text-decoration:none;padding:10px 18px;border-radius:8px\">View or cancel your registration</a></p>";

        return $"""
<!DOCTYPE html>
<html><body style="margin:0;background:#f5f6fa;font-family:Segoe UI,Arial,sans-serif;color:#1f2333">
<div style="max-width:600px;margin:0 auto;padding:24px">
 <div style="background:#ffffff;border:1px solid #e4e6ef;border-radius:12px;padding:24px">
  <h1 style="color:#1f2333;font-size:22px;margin:0 0 12px">You're registered!</h1>
  <p>Hi {E(r.Name)},</p>
  <p>Your seat for <strong>{E(ev.Title)}</strong> is confirmed.</p>
  <table style="border-collapse:collapse;margin:16px 0;color:#1f2333">
    <tr><td style="padding:4px 12px 4px 0;color:#5f6478">When</td><td>{E(when)}</td></tr>
    <tr><td style="padding:4px 12px 4px 0;color:#5f6478">Where</td><td>{E(ev.Venue)}</td></tr>
  </table>
  <p style="color:#5f6478">{description}</p>
  <h2 style="font-size:16px;margin:20px 0 8px">Your details</h2>
  <p>{E(r.Name)}<br>{E(r.Email)}<br>{E(r.PhoneNumber)}<br>{E(r.College)}<br>{E(r.Department)}, year {r.Year}</p>
  <p>Open the attached <strong>invite.ics</strong> to add the event to your calendar.</p>
  {manage}
  <p>{link}</p>
  <p style="color:#8a8fa3">See you there,<br>{E(_site.SiteName)}</p>
 </div>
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
