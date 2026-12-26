using System.Net;

namespace EventRegistration.Tests;

public class AdminTests
{
    public static readonly string[] AdminGetRoutes =
    {
        "/admin", "/admin/events/new", "/admin/events/1/edit", "/admin/events/1/registrations",
        "/admin/events/1/registrations.csv", "/admin/messages", "/admin/email-log", "/admin/events/1/delete",
    };

    public static IEnumerable<object[]> GetRoutes() => AdminGetRoutes.Select(r => new object[] { r });

    [Theory]
    [MemberData(nameof(GetRoutes))]
    public async Task Admin_pages_redirect_to_login_without_auth(string route)
    {
        await using var app = new TestApp();
        app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(3), 10);
        var response = await app.Client().GetAsync(route);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("http://localhost/admin/login", response.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("/admin/events/new")]
    [InlineData("/admin/events/1/edit")]
    [InlineData("/admin/registrations/1/resend")]
    [InlineData("/admin/registrations/1/delete")]
    [InlineData("/admin/events/1/delete")]
    public async Task Admin_posts_are_rejected_without_auth(string route)
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(3), 10);
        await app.Repository.AddRegistrationAsync(new Models.Registration { EventId = ev.Id, Name = "A", Email = "a@example.com" }, DateTimeOffset.UtcNow);
        var client = app.Client();
        // Even with a valid antiforgery token, no cookie means no access.
        var token = await TestApp.AntiforgeryTokenAsync(client, "/admin/login");
        var response = await client.PostAsync(route, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["Form.Title"] = "Hacked", ["Form.Capacity"] = "5",
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/admin/login", response.Headers.Location!.ToString());
        Assert.Equal("Workshop", (await app.Repository.GetEventAsync(1))!.Title);
        Assert.Single(app.Repository.Registrations);
    }

    [Fact]
    public async Task Admin_is_disabled_without_password()
    {
        await using var app = new TestApp();
        app.Settings["ADMIN_PASSWORD"] = "";
        var client = app.Client();
        var page = await client.GetAsync("/admin/login");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
        Assert.Contains("ADMIN_PASSWORD is not set", await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Login_locks_out_after_repeated_wrong_passwords()
    {
        await using var app = new TestApp();
        var client = app.Client();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 6; i++)
        {
            var token = await TestApp.AntiforgeryTokenAsync(client, "/admin/login");
            last = await client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["password"] = "wrong-password-" + i,
            }));
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, last!.StatusCode);
        Assert.Contains("Too many wrong passwords", await last.Content.ReadAsStringAsync());

        // Even the right password is refused while locked out.
        var t = await TestApp.AntiforgeryTokenAsync(client, "/admin/login");
        var right = await client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = t, ["password"] = TestApp.AdminPassword,
        }));
        Assert.Equal(HttpStatusCode.TooManyRequests, right.StatusCode);
    }

    [Fact]
    public async Task Admin_can_log_in_see_registrations_export_csv_and_resend()
    {
        await using var app = new TestApp();
        var ev = app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(3), 10);
        await app.Repository.AddRegistrationAsync(new Models.Registration
        {
            EventId = ev.Id, Name = "=HYPERLINK(\"x\")", Email = "asha@example.com", PhoneNumber = "+91 98765 43210",
            College = "<b>DEI</b>", Department = "CSE", Year = 2,
        }, DateTimeOffset.UtcNow);

        var client = app.Client();
        var token = await TestApp.AntiforgeryTokenAsync(client, "/admin/login");
        var login = await client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["password"] = TestApp.AdminPassword,
        }));
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        var setCookie = string.Join(";", login.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);

        var list = await client.GetAsync($"/admin/events/{ev.Id}/registrations?q=asha");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var html = await list.Content.ReadAsStringAsync();
        Assert.Contains("asha@example.com", html);
        Assert.Contains("&lt;b&gt;DEI&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>DEI</b>", html);

        var csv = await client.GetAsync($"/admin/events/{ev.Id}/registrations.csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType!.MediaType);
        var csvText = await csv.Content.ReadAsStringAsync();
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csvText);
        Assert.Contains("\"'+91 98765 43210\"", csvText);

        var resendToken = await TestApp.AntiforgeryTokenAsync(client, $"/admin/events/{ev.Id}/registrations");
        var resend = await client.PostAsync("/admin/registrations/1/resend", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = resendToken,
        }));
        Assert.Equal(HttpStatusCode.Redirect, resend.StatusCode);
        for (var i = 0; i < 50 && app.EmailSender.Sent.IsEmpty; i++) await Task.Delay(50);
        Assert.Single(app.EmailSender.Sent);
        Assert.Equal("sent", Assert.Single(app.Repository.EmailLog).Status);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/email-log")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Admin_can_create_an_event()
    {
        await using var app = new TestApp();
        var client = app.Client();
        var token = await TestApp.AntiforgeryTokenAsync(client, "/admin/login");
        await client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["password"] = TestApp.AdminPassword,
        }));

        token = await TestApp.AntiforgeryTokenAsync(client, "/admin/events/new");
        var response = await client.PostAsync("/admin/events/new", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Title"] = "Design Sprint",
            ["Form.Description"] = "Two hours of UI work.",
            ["Form.Venue"] = "Lab 3",
            ["Form.StartsAtLocal"] = "2031-05-01T10:00",
            ["Form.EndsAtLocal"] = "2031-05-01T12:00",
            ["Form.Capacity"] = "25",
            ["Form.IsPublished"] = "true",
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var created = Assert.Single(await app.Repository.ListEventsAsync(true, false, DateTimeOffset.UtcNow));
        Assert.Equal("Design Sprint", created.Title);
        // 10:00 in Asia/Kolkata is 04:30 UTC.
        Assert.Equal(new DateTimeOffset(2031, 5, 1, 4, 30, 0, TimeSpan.Zero), created.StartsAt);
    }
}
