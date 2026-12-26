using System.Net;
using System.Text;

namespace EventRegistration.Tests;

public class SecurityTests
{
    [Fact]
    public async Task Oversized_body_is_rejected_with_413()
    {
        await using var app = new TestApp();
        app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(3), 10);
        var body = new StringContent("Form.Name=" + new string('a', 200_000), Encoding.UTF8, "application/x-www-form-urlencoded");
        var response = await app.Client().PostAsync("/events/1/register", body);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Register_posts_are_rate_limited_with_friendly_429()
    {
        await using var app = new TestApp();
        app.Settings["RateLimits:RegisterPerMinute"] = "3";
        app.Repository.Seed("Workshop", DateTimeOffset.UtcNow.AddDays(3), 100);
        var client = app.Client();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            var response = await client.PostAsync("/events/1/register", new FormUrlEncodedContent(new Dictionary<string, string> { ["Form.Name"] = "x" }));
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.Contains("Please wait a minute", await response.Content.ReadAsStringAsync());
                Assert.True(response.Headers.Contains("Retry-After"));
            }
        }
        Assert.Equal(3, statuses.Count(s => s != HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);

        // Reading pages is not limited by the registration policy.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/events/1/register")).StatusCode);
    }

    [Fact]
    public async Task Contact_posts_are_rate_limited()
    {
        await using var app = new TestApp();
        app.Settings["RateLimits:ContactPerMinute"] = "2";
        var client = app.Client();
        HttpStatusCode last = 0;
        for (var i = 0; i < 3; i++)
            last = (await client.PostAsync("/Contact", new FormUrlEncodedContent(new Dictionary<string, string> { ["Name"] = "x" }))).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task Cors_refuses_unknown_origins()
    {
        await using var app = new TestApp();
        var client = app.Client();

        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("Origin", "https://evil.example");
        var response = await client.SendAsync(request);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));

        var preflight = new HttpRequestMessage(HttpMethod.Options, "/events/1/register");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        var preflightResponse = await client.SendAsync(preflight);
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Cors_allows_only_configured_origin_and_never_wildcard()
    {
        await using var app = new TestApp();
        app.Settings["CORS_ALLOWED_ORIGINS"] = "https://club.example.org, *";
        var client = app.Client();

        var good = new HttpRequestMessage(HttpMethod.Get, "/health");
        good.Headers.Add("Origin", "https://club.example.org");
        var goodResponse = await client.SendAsync(good);
        Assert.Equal("https://club.example.org", goodResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());

        var bad = new HttpRequestMessage(HttpMethod.Get, "/health");
        bad.Headers.Add("Origin", "https://evil.example");
        Assert.False((await client.SendAsync(bad)).Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Error_responses_contain_no_stack_trace()
    {
        await using var app = new TestApp();
        app.Repository.ThrowOnList = () => new InvalidOperationException("SECRET-DETAIL at /home/app/internal/path.cs");
        var response = await app.Client().GetAsync("/");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Something went wrong", body);
        Assert.DoesNotContain("SECRET-DETAIL", body);
        Assert.DoesNotContain("InvalidOperationException", body);
        Assert.DoesNotContain("   at ", body);
        Assert.DoesNotContain("/home/", body);
    }

    [Fact]
    public async Task Not_found_has_friendly_page()
    {
        await using var app = new TestApp();
        var response = await app.Client().GetAsync("/events/999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("find that page", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Security_headers_are_set()
    {
        await using var app = new TestApp();
        var response = await app.Client().GetAsync("/Contact");
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("script-src 'self'", csp);
        Assert.DoesNotContain("unsafe-eval", csp);
        Assert.DoesNotContain("unsafe-inline", csp);
        Assert.DoesNotContain("https:", csp);
    }

    [Fact]
    public async Task No_swagger_or_debug_endpoints_in_production()
    {
        await using var app = new TestApp();
        var client = app.Client();
        foreach (var path in new[] { "/swagger", "/swagger/index.html", "/docs" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
    }
}
