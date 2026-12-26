using System.Net;
using System.Text.RegularExpressions;
using EventRegistration.Models;

namespace EventRegistration.Tests;

/// <summary>
/// Every form saves through the repository and what it saved shows up where people look
/// for it afterwards: the attendee's confirmation link, the admin pages and the public list.
/// </summary>
public class RouteAndPersistenceTests
{
    private static async Task<(HttpResponseMessage Response, Registration Saved)> RegisterAsync(TestApp app, HttpClient client, int eventId, string email)
    {
        var url = $"/events/{eventId}/register";
        var response = await TestApp.PostFormAsync(client, url, url, TestApp.RegistrationFields("", email).Where(f => f.Key != "__RequestVerificationToken").ToDictionary(f => f.Key, f => f.Value));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return (response, app.Repository.Registrations.Single(r => r.Email == email && r.EventId == eventId));
    }

    // ---- Attendee side -----------------------------------------------------

    [Fact]
    public async Task Confirmation_link_keeps_working_after_a_refresh()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 10);
        var client = app.Client();
        var (response, saved) = await RegisterAsync(app, client, ev.Id, "asha@example.com");

        var first = await client.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl!.NoStore);
        var firstHtml = await first.Content.ReadAsStringAsync();
        Assert.Contains("You're registered!", firstHtml);
        Assert.Contains("asha@example.com", firstHtml);
        Assert.Contains(saved.ConfirmationCode, firstHtml);

        // A fresh browser with only the link (no cookies, no TempData) still sees the registration.
        var later = await app.Client().GetStringAsync($"/registrations/{saved.ConfirmationCode}");
        Assert.Contains("Your registration", later);
        Assert.Contains("Asha Rao", later);
        Assert.Contains("Workshop", later);
        Assert.Contains("Cancel registration", later);
        Assert.DoesNotContain("You're registered!", later);
    }

    [Fact]
    public async Task Registration_works_without_email_configured_and_is_logged_as_skipped()
    {
        await using var app = new TestApp();
        app.Settings.Remove("Smtp:Host");
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 10);
        var client = app.Client();
        var (response, _) = await RegisterAsync(app, client, ev.Id, "asha@example.com");

        var html = await client.GetStringAsync(response.Headers.Location);
        Assert.Contains("Email confirmations aren't switched on", html);
        for (var i = 0; i < 50 && app.Repository.EmailLog.Count == 0; i++) await Task.Delay(50);
        Assert.Equal("skipped", Assert.Single(app.Repository.EmailLog).Status);
        Assert.Empty(app.EmailSender.Sent);
    }

    [Fact]
    public async Task Attendee_can_cancel_and_the_seat_is_released()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 1);
        var client = app.Client();
        var (_, saved) = await RegisterAsync(app, client, ev.Id, "asha@example.com");
        Assert.Contains("Full", await client.GetStringAsync($"/events/{ev.Id}"));

        var link = $"/registrations/{saved.ConfirmationCode}";
        var cancel = await TestApp.PostFormAsync(client, link, link + "/cancel");
        Assert.Equal(HttpStatusCode.Redirect, cancel.StatusCode);
        Assert.Equal($"/events/{ev.Id}", cancel.Headers.Location!.OriginalString);
        Assert.Empty(app.Repository.Registrations);

        var details = await client.GetStringAsync(cancel.Headers.Location);
        Assert.Contains("is cancelled and your seat has been released", details);
        Assert.Contains("1 seat left", details);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(link)).StatusCode);

        // Someone else can now take the seat.
        await RegisterAsync(app, client, ev.Id, "ravi@example.com");
    }

    [Fact]
    public async Task Cancel_is_refused_once_the_event_has_started()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var client = app.Client();
        var (_, saved) = await RegisterAsync(app, client, ev.Id, "asha@example.com");

        var started = (await app.Repository.GetEventAsync(ev.Id))!;
        started.StartsAt = DateTimeOffset.UtcNow.AddHours(-1);
        started.EndsAt = DateTimeOffset.UtcNow.AddHours(1);
        await app.Repository.UpdateEventAsync(started);

        var link = $"/registrations/{saved.ConfirmationCode}";
        var page = await client.GetStringAsync(link);
        Assert.DoesNotContain("Cancel registration", page);
        Assert.Contains("can no longer be cancelled", page);

        // The page no longer shows a cancel form; post anyway with a token from another page.
        var cancel = await TestApp.PostFormAsync(client, "/Contact", link + "/cancel");
        Assert.Equal(HttpStatusCode.Redirect, cancel.StatusCode);
        Assert.Single(app.Repository.Registrations);
        Assert.Contains(EventRegistration.Services.RegistrationService.CancelClosedMessage, await client.GetStringAsync(cancel.Headers.Location));
    }

    [Theory]
    [InlineData("/registrations/not-a-real-code-at-all-xyz")]
    [InlineData("/registrations/short")]
    [InlineData("/registrations/AAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Unknown_confirmation_links_are_404(string url)
    {
        await using var app = new TestApp();
        var response = await app.Client().GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("find that page", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cancel_post_with_unknown_code_is_404_and_needs_a_token()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var client = app.Client();
        var (_, saved) = await RegisterAsync(app, client, ev.Id, "asha@example.com");

        var noToken = await client.PostAsync($"/registrations/{saved.ConfirmationCode}/cancel", new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        var unknown = await TestApp.PostFormAsync(client, "/Contact", $"/registrations/{ConfirmationCodes.New()}/cancel");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Single(app.Repository.Registrations);
    }

    [Fact]
    public async Task Old_confirmation_url_redirects_to_the_event()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var response = await app.Client().GetAsync($"/events/{ev.Id}/registered");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"/events/{ev.Id}", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Confirmation_email_contains_the_link()
    {
        await using var app = new TestApp();
        app.Settings["PUBLIC_BASE_URL"] = "https://events.example.org";
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var (_, saved) = await RegisterAsync(app, app.Client(), ev.Id, "asha@example.com");
        for (var i = 0; i < 50 && app.EmailSender.Sent.IsEmpty; i++) await Task.Delay(50);
        var sent = Assert.Single(app.EmailSender.Sent);
        Assert.Contains($"https://events.example.org/registrations/{saved.ConfirmationCode}", sent.TextBody);
        Assert.Contains($"https://events.example.org/registrations/{saved.ConfirmationCode}", sent.HtmlBody);
    }

    // ---- Admin side ----------------------------------------------------------

    [Fact]
    public async Task New_registration_and_contact_message_show_up_in_admin()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var visitor = app.Client();
        await RegisterAsync(app, visitor, ev.Id, "asha@example.com");
        await TestApp.PostFormAsync(visitor, "/Contact", "/Contact", new Dictionary<string, string>
        {
            ["Name"] = "Ravi Kumar", ["Email"] = "ravi@example.com", ["Message"] = "Is there parking near the hall?",
        });

        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        var registrations = await admin.GetStringAsync($"/admin/events/{ev.Id}/registrations");
        Assert.Contains("asha@example.com", registrations);
        Assert.Contains("1 registration", registrations);
        Assert.Contains("1 / 5", await admin.GetStringAsync("/admin"));
        var messages = await admin.GetStringAsync("/admin/messages");
        Assert.Contains("Ravi Kumar", messages);
        Assert.Contains("Is there parking near the hall?", messages);
        Assert.Contains("mailto:ravi@example.com", messages);
    }

    [Fact]
    public async Task Admin_event_create_edit_and_delete_reach_the_public_site()
    {
        await using var app = new TestApp();
        var admin = app.Client();
        await TestApp.LoginAsync(admin);

        var created = await TestApp.PostFormAsync(admin, "/admin/events/new", "/admin/events/new", TestApp.EventFields("Design Sprint"));
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        var ev = Assert.Single(await app.Repository.ListEventsAsync(true, false, DateTimeOffset.UtcNow));
        Assert.Contains("Event created", await admin.GetStringAsync(created.Headers.Location));
        var visitor = app.Client();
        Assert.Contains("Design Sprint", await visitor.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/events/{ev.Id}")).StatusCode);

        // Edit: new title and unpublished, so it disappears from the public site.
        var edited = await TestApp.PostFormAsync(admin, $"/admin/events/{ev.Id}/edit", $"/admin/events/{ev.Id}/edit",
            TestApp.EventFields("Design Sprint (moved)", "2031-05-02T10:00", "2031-05-02T13:00", capacity: 40, published: false));
        Assert.Equal(HttpStatusCode.Redirect, edited.StatusCode);
        var saved = (await app.Repository.GetEventAsync(ev.Id))!;
        Assert.Equal("Design Sprint (moved)", saved.Title);
        Assert.Equal(40, saved.Capacity);
        Assert.False(saved.IsPublished);
        Assert.DoesNotContain("Design Sprint", await visitor.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/events/{ev.Id}")).StatusCode);
        Assert.Contains("Draft (hidden)", await admin.GetStringAsync("/admin"));

        // Delete, through the confirmation page.
        var confirm = await admin.GetStringAsync($"/admin/events/{ev.Id}/delete");
        Assert.Contains("can't be undone", confirm);
        var deleted = await TestApp.PostFormAsync(admin, $"/admin/events/{ev.Id}/delete", $"/admin/events/{ev.Id}/delete");
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        Assert.Equal("/admin", deleted.Headers.Location!.OriginalString);
        Assert.Empty(await app.Repository.ListEventsAsync(true, false, DateTimeOffset.UtcNow));
        Assert.Contains("Deleted", await admin.GetStringAsync("/admin"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/admin/events/{ev.Id}/edit")).StatusCode);
    }

    [Fact]
    public async Task Deleting_an_event_deletes_its_registrations_and_their_links()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var other = app.Repository.Seed("Meetup", DateTimeOffset.UtcNow.AddDays(11), capacity: 5);
        var visitor = app.Client();
        var (_, doomed) = await RegisterAsync(app, visitor, ev.Id, "asha@example.com");
        await RegisterAsync(app, visitor, other.Id, "asha@example.com");

        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        Assert.Contains("1 registration", await admin.GetStringAsync($"/admin/events/{ev.Id}/delete"));
        await TestApp.PostFormAsync(admin, $"/admin/events/{ev.Id}/delete", $"/admin/events/{ev.Id}/delete");

        Assert.Equal(other.Id, Assert.Single(app.Repository.Registrations).EventId);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/registrations/{doomed.ConfirmationCode}")).StatusCode);
    }

    [Fact]
    public async Task Admin_can_remove_a_registration()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 1);
        var (_, saved) = await RegisterAsync(app, app.Client(), ev.Id, "asha@example.com");

        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        var page = $"/admin/events/{ev.Id}/registrations";
        var removed = await TestApp.PostFormAsync(admin, page, $"/admin/registrations/{saved.Id}/delete");
        Assert.Equal(HttpStatusCode.Redirect, removed.StatusCode);
        Assert.Equal(page, removed.Headers.Location!.OriginalString);
        Assert.Empty(app.Repository.Registrations);
        var html = await admin.GetStringAsync(page);
        Assert.Contains("seat is free again", html);
        Assert.Contains("No registrations yet", html);
        Assert.Equal(HttpStatusCode.NotFound, (await TestApp.PostFormAsync(admin, page, $"/admin/registrations/{saved.Id}/delete")).StatusCode);
    }

    [Fact]
    public async Task Missing_events_are_404_in_admin()
    {
        await using var app = new TestApp();
        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        foreach (var url in new[] { "/admin/events/42/edit", "/admin/events/42/registrations", "/admin/events/42/delete", "/admin/events/42/registrations.csv" })
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await TestApp.PostFormAsync(admin, "/admin", "/admin/events/42/edit", TestApp.EventFields("Ghost"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await TestApp.PostFormAsync(admin, "/admin", "/admin/events/42/delete")).StatusCode);
        Assert.Empty(await app.Repository.ListEventsAsync(true, false, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Event_form_validation_keeps_the_input_and_saves_nothing()
    {
        await using var app = new TestApp();
        var admin = app.Client();
        await TestApp.LoginAsync(admin);

        var past = await TestApp.PostFormAsync(admin, "/admin/events/new", "/admin/events/new", TestApp.EventFields("Old Meetup", "2020-01-01T10:00", "2020-01-01T12:00"));
        Assert.Equal(HttpStatusCode.BadRequest, past.StatusCode);
        var html = await past.Content.ReadAsStringAsync();
        Assert.Contains("has to start in the future", html);
        Assert.Contains("value=\"Old Meetup\"", html);

        var backwards = await TestApp.PostFormAsync(admin, "/admin/events/new", "/admin/events/new", TestApp.EventFields("Backwards", "2031-01-01T12:00", "2031-01-01T10:00"));
        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        Assert.Contains("must end after it starts", await backwards.Content.ReadAsStringAsync());
        Assert.Empty(await app.Repository.ListEventsAsync(true, false, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Capacity_cannot_drop_below_current_registrations()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var visitor = app.Client();
        await RegisterAsync(app, visitor, ev.Id, "a@example.com");
        await RegisterAsync(app, visitor, ev.Id, "b@example.com");

        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        var url = $"/admin/events/{ev.Id}/edit";
        var response = await TestApp.PostFormAsync(admin, url, url, TestApp.EventFields("Workshop", capacity: 1));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("lower than the 2 people already registered", await response.Content.ReadAsStringAsync());
        Assert.Equal(5, (await app.Repository.GetEventAsync(ev.Id))!.Capacity);
    }

    [Fact]
    public async Task Login_page_sends_a_signed_in_admin_to_the_dashboard()
    {
        await using var app = new TestApp();
        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        var response = await admin.GetAsync("/admin/login");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/admin", response.Headers.Location!.OriginalString);

        await TestApp.PostFormAsync(admin, "/admin", "/admin/logout");
        Assert.Equal(HttpStatusCode.Redirect, (await admin.GetAsync("/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/admin/login")).StatusCode);
    }

    [Fact]
    public async Task Resend_without_email_configured_says_so()
    {
        await using var app = new TestApp();
        app.Settings.Remove("Smtp:Host");
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var (_, saved) = await RegisterAsync(app, app.Client(), ev.Id, "asha@example.com");
        var admin = app.Client();
        await TestApp.LoginAsync(admin);
        var page = $"/admin/events/{ev.Id}/registrations";
        var resend = await TestApp.PostFormAsync(admin, page, $"/admin/registrations/{saved.Id}/resend");
        Assert.Contains("Email is not set up", await admin.GetStringAsync(resend.Headers.Location));
    }

    // ---- Links and assets ----------------------------------------------------

    private static readonly Regex Href = new("(?:href|action)=\"(/[^\"#]*)\"", RegexOptions.Compiled);

    [Fact]
    public async Task Every_link_on_every_page_resolves()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        app.Repository.Seed("Full one", DateTimeOffset.UtcNow.AddDays(12), capacity: 1);
        var client = app.Client();
        var (_, saved) = await RegisterAsync(app, client, ev.Id, "asha@example.com");
        await RegisterAsync(app, client, 2, "ravi@example.com");
        await TestApp.LoginAsync(client);

        var pages = new[]
        {
            "/", $"/events/{ev.Id}", $"/events/{ev.Id}/register", "/events/2", "/Contact", "/Home/Privacy",
            $"/registrations/{saved.ConfirmationCode}", "/admin", "/admin/events/new", $"/admin/events/{ev.Id}/edit",
            $"/admin/events/{ev.Id}/registrations", $"/admin/events/{ev.Id}/delete", "/admin/messages", "/admin/email-log",
        };
        var checkedLinks = new HashSet<string>();
        foreach (var page in pages)
        {
            var response = await client.GetAsync(page);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{page} returned {(int)response.StatusCode}");
            var html = await response.Content.ReadAsStringAsync();
            foreach (Match m in Href.Matches(html))
            {
                var link = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
                // Form actions are POST-only; those are covered by the tests above.
                if (m.Value.StartsWith("action=") || !checkedLinks.Add(link)) continue;
                var linked = await client.GetAsync(link);
                Assert.True(linked.StatusCode == HttpStatusCode.OK, $"{page} links to {link}, which returned {(int)linked.StatusCode}");
            }
        }
        Assert.Contains("/css/site.css", string.Join(" ", checkedLinks.Select(l => l.Split('?')[0])));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/events/1")]
    [InlineData("/events/1/register")]
    [InlineData("/Contact")]
    [InlineData("/admin/login")]
    [InlineData("/nope")]
    public async Task Pages_use_only_local_assets_and_no_inline_code(string url)
    {
        await using var app = new TestApp();
        app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(10), capacity: 5);
        var html = await (await app.Client().GetAsync(url)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("https://", html.Replace("https://events.example.org", ""));
        Assert.DoesNotContain("style=\"", html);
        Assert.DoesNotContain("<style", html);
        Assert.DoesNotMatch("<script(?![^>]*\\ssrc=)", html);
        Assert.Contains("/lib/bootstrap/dist/css/bootstrap.min.css", html);
        Assert.Contains("Skip to main content", html);
    }

    [Fact]
    public async Task Nav_marks_the_current_page()
    {
        await using var app = new TestApp();
        var html = await app.Client().GetStringAsync("/Contact");
        Assert.Matches("class=\"nav-link active\" aria-current=\"page\" href=\"/Contact\"", html);
        Assert.DoesNotMatch("class=\"nav-link active\" aria-current=\"page\" href=\"/\"", html);
    }
}
