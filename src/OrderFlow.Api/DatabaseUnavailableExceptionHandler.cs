using System.Data.Common;
using Microsoft.AspNetCore.Diagnostics;

namespace OrderFlow.Api;

/// <summary>Qualquer falha de banco vira 503, com corpo ProblemDetails e header Retry-After.</summary>
public sealed class DatabaseUnavailableExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<DatabaseUnavailableExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DbException)
        {
            return false;
        }

        logger.LogError("Database unavailable while handling {method} {path}: {error}",
            httpContext.Request.Method, httpContext.Request.Path, exception.Message);

        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        httpContext.Response.Headers.RetryAfter = "5";

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Database unavailable",
                Detail = "The order store is unavailable. Retry later with the same Idempotency-Key.",
            },
        });
    }
}
