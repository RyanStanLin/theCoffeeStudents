using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace PhotoViewer.Middleware;

internal sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;

    public static ApiError BadRequest(string message) => new(StatusCodes.Status400BadRequest, message);
    public static ApiError Unauthorized(string message) => new(StatusCodes.Status401Unauthorized, message);
    public static ApiError Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    public static ApiError Unsupported(string message) => new(StatusCodes.Status415UnsupportedMediaType, message);
    public static ApiError TooLarge(string message) => new(StatusCodes.Status413PayloadTooLarge, message);
}

internal sealed class ApiExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var (status, detail) = exception switch
        {
            ApiError error => (error.Status, error.Message),
            BadHttpRequestException error => (error.StatusCode, "The request could not be read."),
            SqliteException { SqliteErrorCode: 5 or 6 } => (StatusCodes.Status503ServiceUnavailable, "The database is busy. Retry shortly."),
            _ => (0, null)
        };

        if (status == 0)
            return false;

        context.Response.StatusCode = status;
        if (status == StatusCodes.Status503ServiceUnavailable)
            context.Response.Headers.RetryAfter = "2";
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails { Status = status, Detail = detail }
        });
    }
}
