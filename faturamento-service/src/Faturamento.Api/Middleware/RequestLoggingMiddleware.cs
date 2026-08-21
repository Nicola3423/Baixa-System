using System.Diagnostics;

namespace Faturamento.Api.Middleware;

public sealed class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var startedAt = Stopwatch.GetTimestamp();

        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            var elapsedMilliseconds = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            var requestCancelled = context.RequestAborted.IsCancellationRequested;
            var statusCode = requestCancelled ? 499 : context.Response.StatusCode;
            var level = requestCancelled || statusCode >= 500
                ? LogLevel.Warning
                : LogLevel.Information;

            _logger.Log(
                level,
                "HTTP request completed. Method={Method} Path={Path} StatusCode={StatusCode} ElapsedMs={ElapsedMs} TraceId={TraceId} Cancelled={Cancelled}",
                context.Request.Method,
                context.Request.Path.Value,
                statusCode,
                Math.Round(elapsedMilliseconds, 2),
                Activity.Current?.TraceId.ToString(),
                requestCancelled);
        }
    }
}
