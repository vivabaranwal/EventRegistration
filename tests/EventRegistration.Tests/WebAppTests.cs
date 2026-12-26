using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Text.Json;
using EventRegistration.Data;

namespace EventRegistration.Tests;

public class WebAppTests
{
    [Fact]
    public async Task Health_reports_database_and_smtp_status()
    {
        await using var app = new TestApp();
        var response = await app.Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("notconfigured", json.RootElement.GetProperty("database").GetProperty("state").GetString());
        Assert.True(json.RootElement.GetProperty("smtp").GetProperty("configured").GetBoolean());
        Assert.True(json.RootElement.GetProperty("admin").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Health_stays_200_when_nothing_is_configured()
    {
        await using var app = new TestApp();
        app.Settings.Remove("ADMIN_PASSWORD");
        app.Settings.Remove("Smtp:Host");
        var response = await app.Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"degraded\"", body);
        Assert.Contains("SMTP is not configured", body);
    }

    [Fact]
    public async Task Home_lists_upcoming_events_and_shows_full_ones_as_closed()
    {
        await using var app = new TestApp();
        app.Repository.Seed("Open Workshop", DateTimeOffset.UtcNow.AddDays(10), 5);
        var full = app.Repository.Seed("Tiny Meetup", DateTimeOffset.UtcNow.AddDays(11), 1);
        await app.Repository.AddRegistrationAsync(new Models.Registration { EventId = full.Id, Email = "x@example.com", Name = "X" }, DateTimeOffset.UtcNow);
        app.Repository.Seed("Hidden", DateTimeOffset.UtcNow.AddDays(12), 5, published: false);

        var html = await app.Client().GetStringAsync("/");
        Assert.Contains("Open Workshop", html);
        Assert.Contains("Tiny Meetup", html);
        Assert.Contains("badge-full\">Full</span>", html);
        Assert.Contains("Registrations closed: this event is full.", await app.Client().GetStringAsync($"/events/{full.Id}"));
        Assert.DoesNotContain("Hidden", html);
    }

    [Fact]
    public async Task Register_end_to_end_then_refuse_duplicate_and_full()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 1);
        var client = app.Client();
        var url = $"/events/{ev.Id}/register";

        var token = await TestApp.AntiforgeryTokenAsync(client, url);
        var ok = await client.PostAsync(url, new FormUrlEncodedContent(TestApp.RegistrationFields(token, "asha@example.com")));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        var saved = Assert.Single(app.Repository.Registrations);
        Assert.Equal($"/registrations/{saved.ConfirmationCode}", ok.Headers.Location!.OriginalString);

        var confirmation = await client.GetStringAsync(ok.Headers.Location);
        Assert.Contains("A confirmation email with a calendar invite is on its way to", confirmation);
        Assert.Contains("asha@example.com", confirmation);
        Assert.Single(app.Repository.Registrations);

        // The background sender picks the job up; the fake records the message.
        for (var i = 0; i < 50 && app.EmailSender.Sent.IsEmpty; i++) await Task.Delay(50);
        var sent = Assert.Single(app.EmailSender.Sent);
        Assert.Equal("asha@example.com", sent.To.Mailboxes.Single().Address);
        Assert.Contains(sent.Attachments, a => a.ContentType.MimeType == "text/calendar");

        // Same email again: refused politely. The event is now full too, so the form shows it closed.
        token = await TestApp.AntiforgeryTokenAsync(client, url);
        Assert.Contains("Registrations closed", await client.GetStringAsync(url));
        var full = await client.PostAsync(url, new FormUrlEncodedContent(TestApp.RegistrationFields(token, "other@example.com")));
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Contains("Registrations closed", await full.Content.ReadAsStringAsync());
        Assert.Single(app.Repository.Registrations);
    }

    [Fact]
    public async Task Duplicate_email_gets_friendly_message()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 10);
        var client = app.Client();
        var url = $"/events/{ev.Id}/register";

        var token = await TestApp.AntiforgeryTokenAsync(client, url);
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(url, new FormUrlEncodedContent(TestApp.RegistrationFields(token, "asha@example.com")))).StatusCode);
        token = await TestApp.AntiforgeryTokenAsync(client, url);
        var dup = await client.PostAsync(url, new FormUrlEncodedContent(TestApp.RegistrationFields(token, "ASHA@example.com")));
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Contains("already registered", await dup.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Invalid_registration_returns_400_with_messages()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 10);
        var client = app.Client();
        var url = $"/events/{ev.Id}/register";
        var fields = TestApp.RegistrationFields(await TestApp.AntiforgeryTokenAsync(client, url), "nope");
        fields["Form.Year"] = "7";
        var response = await client.PostAsync(url, new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Invalid email format", html);
        Assert.Contains("Year must be between 1 and 4", html);
        Assert.Empty(app.Repository.Registrations);
    }

    [Fact]
    public async Task Honeypot_submission_is_not_saved()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 10);
        var client = app.Client();
        var url = $"/events/{ev.Id}/register";
        var fields = TestApp.RegistrationFields(await TestApp.AntiforgeryTokenAsync(client, url), "bot@example.com");
        fields["Form.Website"] = "http://spam.example";
        var response = await client.PostAsync(url, new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty(app.Repository.Registrations);
    }

    [Fact]
    public async Task Post_without_antiforgery_token_is_rejected()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 10);
        var fields = TestApp.RegistrationFields("bogus", "asha@example.com");
        fields.Remove("__RequestVerificationToken");
        var response = await app.Client().PostAsync($"/events/{ev.Id}/register", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(app.Repository.Registrations);
    }

    [Fact]
    public async Task Contact_message_is_saved()
    {
        await using var app = new TestApp();
        var client = app.Client();
        var token = await TestApp.AntiforgeryTokenAsync(client, "/Contact");
        var response = await client.PostAsync("/Contact", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["Name"] = "Ravi", ["Email"] = "ravi@example.com", ["Message"] = "Is there parking?",
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("Is there parking?", Assert.Single(app.Repository.Messages).Message);
        Assert.Contains("your message has been sent", await client.GetStringAsync(response.Headers.Location));
    }

    [Fact]
    public async Task Pages_show_clear_message_when_database_is_not_configured()
    {
        // The real Postgres repository with no connection string.
        await using var app = new NoDatabaseApp();
        var response = await app.CreateClient().GetAsync("/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("database is not configured", await response.Content.ReadAsStringAsync());
    }

    private sealed class NoDatabaseApp : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
            builder.UseEnvironment("Production");
    }
}
