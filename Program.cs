using System.Text.Json;
using EventRegistration.Data;
using EventRegistration.Infrastructure;
using EventRegistration.Services;
using EventRegistration.Services.Email;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

// Render (and most hosts) tell the app which port to listen on through $PORT.
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port) && int.TryParse(port, out var portNumber))
    builder.WebHost.UseUrls($"http://0.0.0.0:{portNumber}");

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = RequestSizeLimit.MaxBodyBytes;
    options.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
});

builder.Services.Configure<FormOptions>(options =>
{
    options.ValueLengthLimit = 8 * 1024;
    options.KeyLengthLimit = 256;
    options.ValueCountLimit = 64;
    options.MultipartBodyLengthLimit = RequestSizeLimit.MaxBodyBytes;
});

// Behind Render's proxy: trust X-Forwarded-For/Proto from the proxy in front of the app.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
    options.ForwardLimit = int.TryParse(builder.Configuration["FORWARDED_HOPS"], out var hops) && hops > 0 ? hops : 1;
});

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<DatabaseExceptionFilter>();
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "__er_af";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

builder.Services.AddAuthentication(AdminAuth.Scheme)
    .AddCookie(AdminAuth.Scheme, options =>
    {
        options.LoginPath = "/admin/login";
        options.LogoutPath = "/admin/logout";
        options.AccessDeniedPath = "/admin/login";
        options.Cookie.Name = "__er_admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        // Secure on Render (HTTPS via X-Forwarded-Proto); plain http only works for local runs.
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Admin", policy => policy.AddAuthenticationSchemes(AdminAuth.Scheme).RequireAuthenticatedUser()));

// No cross-origin access unless CORS_ALLOWED_ORIGINS lists origins (comma-separated). Never "*".
var corsOrigins = (builder.Configuration["CORS_ALLOWED_ORIGINS"] ?? string.Empty)
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Where(o => o != "*" && Uri.TryCreate(o, UriKind.Absolute, out _))
    .ToArray();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
{
    if (corsOrigins.Length > 0) policy.WithOrigins(corsOrigins).WithMethods("GET").AllowAnyHeader();
}));

builder.Services.AddAppRateLimiting(builder.Configuration);

// Keep data-protection keys (cookies, form tokens) in Postgres when a database is configured.
builder.Services.AddDataProtection().SetApplicationName("EventRegistration");
builder.Services.AddOptions<KeyManagementOptions>().Configure<Database, ILoggerFactory>((options, db, loggers) =>
{
    if (db.IsConfigured)
        options.XmlRepository = new PostgresXmlRepository(db, loggers.CreateLogger<PostgresXmlRepository>());
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => SiteOptions.FromConfiguration(builder.Configuration, sp.GetRequiredService<ILogger<SiteOptions>>()));
builder.Services.AddSingleton<Database>();
builder.Services.AddSingleton<DatabaseStatus>();
builder.Services.AddSingleton<IEventRepository, PostgresEventRepository>();
builder.Services.AddSingleton<RegistrationService>();
builder.Services.AddSingleton<AdminAuth>();
builder.Services.AddSingleton<LoginThrottle>();

builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.Configure<EmailRetryOptions>(_ => { });
builder.Services.AddSingleton<EmailComposer>();
builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
builder.Services.AddSingleton<EmailQueue>();
builder.Services.AddSingleton<EmailDispatcher>();
builder.Services.AddHostedService<DatabaseInitializer>();
builder.Services.AddHostedService<EmailBackgroundService>();

var app = builder.Build();

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/Home/Status/{0}");
app.UseSecurityHeaders();
app.UseRequestBodyLimit();

// Render terminates HTTPS and already redirects http to https; a second redirect here would
// break its internal health check. Opt in with FORCE_HTTPS_REDIRECT=true on other hosts.
if (string.Equals(app.Configuration["FORCE_HTTPS_REDIRECT"], "true", StringComparison.OrdinalIgnoreCase))
    app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseRouting();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", (DatabaseStatus db, AdminAuth admin, Microsoft.Extensions.Options.IOptionsMonitor<SmtpOptions> smtp, HttpContext ctx) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var smtpOptions = smtp.CurrentValue;
    var healthy = db.State == DatabaseState.Ready && smtpOptions.IsConfigured;
    // Always 200 while the process is up, so a missing setting never makes Render restart-loop the app.
    return Results.Json(new
    {
        status = healthy ? "ok" : "degraded",
        database = new { state = db.State.ToString().ToLowerInvariant(), message = db.Message },
        smtp = new { configured = smtpOptions.IsConfigured, message = smtpOptions.Problem ?? "SMTP is configured." },
        admin = new { enabled = admin.Enabled, message = admin.DisabledReason ?? "Admin area is enabled." },
        time = DateTimeOffset.UtcNow,
    }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
}).DisableRateLimiting();

// Old URL from the single-event version of the site.
app.MapGet("/Registration/Register", () => Results.Redirect("/"));

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

public partial class Program { }
