using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace EventRegistration.Infrastructure;

public static class RateLimitPolicies
{
    public const string Register = "register";
    public const string Contact = "contact";
    public const string AdminLogin = "admin-login";
    public const string AdminWrite = "admin-write";

    public static IServiceCollection AddAppRateLimiting(this IServiceCollection services, IConfiguration config)
    {
        int Read(string key, int fallback) => int.TryParse(config[$"RateLimits:{key}"], out var v) && v > 0 ? v : fallback;

        var window = TimeSpan.FromMinutes(1);
        var registerLimit = Read("RegisterPerMinute", 10);
        var contactLimit = Read("ContactPerMinute", 5);
        var loginLimit = Read("AdminLoginPerMinute", 10);
        var adminWriteLimit = Read("AdminWritePerMinute", 30);
        var globalLimit = Read("GlobalPerMinute", 300);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, ct) =>
            {
                var response = context.HttpContext.Response;
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                response.Headers.RetryAfter = "60";
                response.ContentType = "text/html; charset=utf-8";
                await response.WriteAsync(TooManyRequestsPage, ct);
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                RateLimitPartition.GetFixedWindowLimiter("global:" + ClientIp.Get(ctx),
                    _ => Fixed(globalLimit, window)));

            options.AddPolicy(Register, ctx => PerIpForPosts(ctx, Register, registerLimit, window));
            options.AddPolicy(Contact, ctx => PerIpForPosts(ctx, Contact, contactLimit, window));
            options.AddPolicy(AdminLogin, ctx => PerIpForPosts(ctx, AdminLogin, loginLimit, window));
            options.AddPolicy(AdminWrite, ctx => PerIpForPosts(ctx, AdminWrite, adminWriteLimit, window));
        });
        return services;
    }

    private static FixedWindowRateLimiterOptions Fixed(int limit, TimeSpan window) => new()
    {
        PermitLimit = limit,
        Window = window,
        QueueLimit = 0,
        AutoReplenishment = true,
    };

    /// <summary>Only POSTs count; reading a page is never limited by these policies.</summary>
    private static RateLimitPartition<string> PerIpForPosts(HttpContext ctx, string name, int limit, TimeSpan window) =>
        HttpMethods.IsPost(ctx.Request.Method)
            ? RateLimitPartition.GetFixedWindowLimiter($"{name}:{ClientIp.Get(ctx)}", _ => Fixed(limit, window))
            : RateLimitPartition.GetNoLimiter($"{name}:read");

    public static readonly string TooManyRequestsPage = $"""
<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Too many requests</title>
<link rel="stylesheet" href="/lib/bootstrap/dist/css/bootstrap.min.css"><link rel="stylesheet" href="/css/site.css"></head>
<body><main class="container py-5"><div class="row justify-content-center"><div class="col-md-8 col-lg-6">
<div class="card text-center"><div class="card-body p-5">
<p class="status-code mb-3">429</p>
<h1 class="h4 mb-3">Slow down a little</h1>
<p class="text-muted">{WebUtility.HtmlEncode("You've sent too many requests in a short time. Please wait a minute and try again.")}</p>
<a class="btn btn-primary" href="/">Back to events</a>
</div></div></div></div></main></body></html>
""";
}
