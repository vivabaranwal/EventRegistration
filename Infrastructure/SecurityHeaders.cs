namespace EventRegistration.Infrastructure;

public static class SecurityHeaders
{
    // Font Awesome comes from cdnjs; site.js injects small <style> blocks, hence 'unsafe-inline' for styles only.
    public const string ContentSecurityPolicy =
        "default-src 'self'; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline' https://cdnjs.cloudflare.com; " +
        "font-src 'self' https://cdnjs.cloudflare.com data:; " +
        "img-src 'self' data:; " +
        "connect-src 'self'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'; " +
        "base-uri 'self'; " +
        "object-src 'none'";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var h = context.Response.Headers;
                h["X-Content-Type-Options"] = "nosniff";
                h["X-Frame-Options"] = "DENY";
                h["Referrer-Policy"] = "strict-origin-when-cross-origin";
                h["Content-Security-Policy"] = ContentSecurityPolicy;
                h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), interest-cohort=()";
                h["Cross-Origin-Opener-Policy"] = "same-origin";
                return Task.CompletedTask;
            });
            await next();
        });
}

/// <summary>
/// Rejects request bodies over the limit with 413 before anything reads them. Kestrel's own
/// MaxRequestBodySize is set to the same value as a second line of defence.
/// </summary>
public static class RequestSizeLimit
{
    public const long MaxBodyBytes = 64 * 1024;

    public static IApplicationBuilder UseRequestBodyLimit(this IApplicationBuilder app, long maxBytes = MaxBodyBytes) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.ContentLength is long length && length > maxBytes)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("Request too large.");
                return;
            }

            var feature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = maxBytes;
            await next();
        });
}

public static class ClientIp
{
    public static string Get(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
