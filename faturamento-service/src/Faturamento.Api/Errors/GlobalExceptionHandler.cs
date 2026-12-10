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
                "Requisição cancelada pelo cliente. Method={Method} Path={Path}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value);
            return true;
        }

        _logger.LogError(
            exception,
            "Exceção não tratada. Method={Method} Path={Path}",
            httpContext.Request.Method,
            httpContext.Request.Path.Value);

        await ApiProblemDetails.EscreverAsync(
            httpContext,
            StatusCodes.Status500InternalServerError,
            "Erro interno",
            "Ocorreu um erro inesperado ao processar a requisição.",
            "server.unexpected_error").ConfigureAwait(false);

        return true;
    }
}
