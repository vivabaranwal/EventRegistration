using EventRegistration.Services;
using EventRegistration.Services.Email;
using MimeKit;

namespace EventRegistration.Tests;

public class EmailComposerTests
{
    private static readonly SmtpOptions Smtp = new()
    {
        Host = "smtp.example.org", Port = 2525, User = "user", Password = "placeholder",
        From = "events@example.org", FromName = "Founders Club",
    };

    private static MimeMessage Compose(Action<EventRegistration.Models.Registration>? tweak = null)
    {
        var reg = IcsBuilderTests.SampleRegistration();
        tweak?.Invoke(reg);
        var composer = new EmailComposer(new SiteOptions { SiteName = "Founders Club", PublicBaseUrl = "https://events.example.org" });
        return composer.Compose(IcsBuilderTests.SampleEvent(), reg, Smtp, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void Sets_subject_sender_and_recipient()
    {
        var message = Compose();
        Assert.Equal("Registration confirmed: Hack, Learn; Build", message.Subject);
        var to = Assert.Single(message.To.Mailboxes);
        Assert.Equal("asha@example.com", to.Address);
        Assert.Equal("Asha Rao", to.Name);
        var from = Assert.Single(message.From.Mailboxes);
        Assert.Equal("events@example.org", from.Address);
        Assert.Equal("Founders Club", from.Name);
    }

    [Fact]
    public void Has_text_html_and_ics_attachment()
    {
        var message = Compose();
        Assert.Contains("You're registered for Hack, Learn; Build", message.TextBody);
        Assert.Contains("BEL Block, Hall 2", message.TextBody);
        Assert.Contains("<strong>Hack, Learn; Build</strong>", message.HtmlBody);
        Assert.Contains("https://events.example.org/events/7", message.HtmlBody);

        var attachment = Assert.Single(message.Attachments.OfType<MimePart>());
        Assert.Equal("invite.ics", attachment.FileName);
        Assert.Equal("text/calendar", attachment.ContentType.MimeType);
        Assert.Equal("PUBLISH", attachment.ContentType.Parameters["method"]);

        using var stream = new MemoryStream();
        attachment.Content!.DecodeTo(stream);
        var ics = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("BEGIN:VEVENT", ics);
        Assert.Contains("DTSTART:20300310T043000Z", ics);
        Assert.Contains("SUMMARY:Hack\\, Learn\\; Build", ics);
    }

    [Fact]
    public void Escapes_user_values_in_html()
    {
        var message = Compose(r => { r.Name = "<script>alert(1)</script>"; r.College = "A & B \"College\""; });
        Assert.DoesNotContain("<script>", message.HtmlBody);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", message.HtmlBody);
        Assert.Contains("A &amp; B &quot;College&quot;", message.HtmlBody);
    }

    [Fact]
    public void Header_values_never_contain_newlines()
    {
        var message = Compose(r => r.Name = "Asha\r\nBcc: victim@example.com");
        var to = Assert.Single(message.To.Mailboxes);
        Assert.DoesNotContain("\n", to.Name ?? string.Empty);
        Assert.DoesNotContain("\r", to.Name ?? string.Empty);
        Assert.Empty(message.Bcc);
        var subject = EmailComposer.SubjectFor(new EventRegistration.Models.EventItem { Title = "Evil\r\nBcc: x@example.com" });
        Assert.DoesNotContain('\n', subject);
        Assert.DoesNotContain('\r', subject);
    }

    [Fact]
    public void Smtp_options_report_what_is_missing()
    {
        Assert.False(new SmtpOptions().IsConfigured);
        Assert.Contains("Smtp__Host", new SmtpOptions().Problem);
        Assert.Contains("Smtp__From", new SmtpOptions { Host = "h" }.Problem);
        Assert.Contains("Smtp__Password", new SmtpOptions { Host = "h", From = "a@example.com", User = "u" }.Problem);
        Assert.True(Smtp.IsConfigured);
    }

    [Theory]
    [InlineData(465, "auto", MailKit.Security.SecureSocketOptions.SslOnConnect)]
    [InlineData(587, "auto", MailKit.Security.SecureSocketOptions.StartTls)]
    [InlineData(2525, "auto", MailKit.Security.SecureSocketOptions.StartTls)]
    [InlineData(1025, "none", MailKit.Security.SecureSocketOptions.None)]
    public void Picks_tls_mode_from_port(int port, string security, MailKit.Security.SecureSocketOptions expected) =>
        Assert.Equal(expected, SmtpEmailSender.ResolveSecurity(new SmtpOptions { Port = port, Security = security }));
}
