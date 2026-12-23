using System.Data.Common;
using EventRegistration.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace EventRegistration.Infrastructure;

/// <summary>
/// Turns "no database" and "database unreachable" into a friendly 503 page instead of an error.
/// Any other exception goes to the normal error page, which never shows details.
/// </summary>
public sealed class DatabaseExceptionFilter : IExceptionFilter
{
    private readonly IModelMetadataProvider _metadata;
    private readonly ILogger<DatabaseExceptionFilter> _logger;

    public DatabaseExceptionFilter(IModelMetadataProvider metadata, ILogger<DatabaseExceptionFilter> logger)
    {
        _metadata = metadata;
        _logger = logger;
    }

    public void OnException(ExceptionContext context)
    {
        string? message = context.Exception switch
        {
            DatabaseNotConfiguredException => "The site is not set up yet: the database is not configured (DATABASE_URL is missing).",
            DbException or TimeoutException => "The database is not reachable right now. It may be waking up; please try again in a minute.",
            _ => null,
        };
        if (message is null) return;

        if (context.Exception is not DatabaseNotConfiguredException)
            _logger.LogError(context.Exception, "Database error on {Path}", context.HttpContext.Request.Path);

        context.Result = new ViewResult
        {
            ViewName = "Unavailable",
            StatusCode = StatusCodes.Status503ServiceUnavailable,
            ViewData = new ViewDataDictionary(_metadata, context.ModelState) { ["Message"] = message },
        };
        context.ExceptionHandled = true;
    }
}
