using System.Net;
using System.Text.RegularExpressions;
using EventRegistration.Data;
using EventRegistration.Services.Email;
using EventRegistration.Tests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EventRegistration.Tests;

/// <summary>The real app in Production mode, with the in-memory repository and a fake email sender.</summary>
public sealed class TestApp : WebApplicationFactory<Program>
{
    public const string AdminPassword = "test-admin-password-123";

    public InMemoryEventRepository Repository { get; } = new();
    public FakeEmailSender EmailSender { get; } = new();
    public Dictionary<string, string?> Settings { get; } = new()
    {
        ["ADMIN_PASSWORD"] = AdminPassword,
        ["Smtp:Host"] = "smtp.example.invalid",
        ["Smtp:Port"] = "2525",
        ["Smtp:User"] = "user",
        ["Smtp:Password"] = "placeholder",
        ["Smtp:From"] = "events@example.org",
        ["EVENT_TIMEZONE"] = "Asia/Kolkata",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IEventRepository>(Repository);
            services.AddSingleton<IEmailSender>(EmailSender);
            services.Configure<EmailRetryOptions>(o => o.Delays = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero });
        });
    }

    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public static async Task<string> AntiforgeryTokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"");
        Assert.True(match.Success, "No antiforgery token on " + url);
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }

    /// <summary>Signs the client in to /admin with the test password.</summary>
    public static async Task LoginAsync(HttpClient client)
    {
        var token = await AntiforgeryTokenAsync(client, "/admin/login");
        var response = await client.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["password"] = AdminPassword,
        }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }

    /// <summary>GETs a page for its antiforgery token, then POSTs the fields with it.</summary>
    public static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string pageUrl, string postUrl, Dictionary<string, string>? fields = null)
    {
        var all = new Dictionary<string, string>(fields ?? new Dictionary<string, string>())
        {
            ["__RequestVerificationToken"] = await AntiforgeryTokenAsync(client, pageUrl),
        };
        return await client.PostAsync(postUrl, new FormUrlEncodedContent(all));
    }

    public static Dictionary<string, string> EventFields(string title, string start = "2031-05-01T10:00", string end = "2031-05-01T12:00",
        int capacity = 25, bool published = true) => new()
    {
        ["Form.Title"] = title,
        ["Form.Description"] = "Two hours of hands-on work.",
        ["Form.Venue"] = "Lab 3",
        ["Form.StartsAtLocal"] = start,
        ["Form.EndsAtLocal"] = end,
        ["Form.Capacity"] = capacity.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Form.IsPublished"] = published ? "true" : "false",
    };

    public static Dictionary<string, string> RegistrationFields(string token, string email) => new()
    {
        ["__RequestVerificationToken"] = token,
        ["Form.Name"] = "Asha Rao",
        ["Form.Email"] = email,
        ["Form.PhoneNumber"] = "+91 98765 43210",
        ["Form.College"] = "DEI",
        ["Form.Department"] = "CSE",
        ["Form.Year"] = "2",
        ["Form.Website"] = "",
    };
}
