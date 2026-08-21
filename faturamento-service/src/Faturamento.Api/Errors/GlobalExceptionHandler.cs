using Microsoft.AspNetCore.Diagnostics;

namespace Faturamento.Api.Errors;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (httpContext.RequestAborted.IsCancellationRequested &&
            exception is OperationCanceledException)
        {
            _logger.LogInformation(
                "Request cancelled by client. Method={Method} Path={Path}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value);
            return true;
        }

        _logger.LogError(
            exception,
            "Unhandled exception. Method={Method} Path={Path}",
            httpContext.Request.Method,
            httpContext.Request.Path.Value);

        await ApiProblemDetails.WriteAsync(
            httpContext,
            StatusCodes.Status500InternalServerError,
            "Erro interno",
            "Ocorreu um erro inesperado ao processar a requisição.",
            "server.unexpected_error").ConfigureAwait(false);

        return true;
    }
}
