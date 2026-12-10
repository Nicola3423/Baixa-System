using System.Diagnostics;

namespace Faturamento.Api.Middleware;

public sealed class RequestLoggingMiddleware
{
    private readonly RequestDelegate _proximo;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate proximo, ILogger<RequestLoggingMiddleware> logger)
    {
        _proximo = proximo;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext contexto)
    {
        var iniciadoEm = Stopwatch.GetTimestamp();

        try
        {
            await _proximo(contexto).ConfigureAwait(false);
        }
        finally
        {
            var duracaoMilissegundos = Stopwatch.GetElapsedTime(iniciadoEm).TotalMilliseconds;
            var requisicaoCancelada = contexto.RequestAborted.IsCancellationRequested;
            var codigoStatus = requisicaoCancelada ? 499 : contexto.Response.StatusCode;
            var nivel = requisicaoCancelada || codigoStatus >= 500
                ? LogLevel.Warning
                : LogLevel.Information;

            _logger.Log(
                nivel,
                "Requisição HTTP concluída. Method={Method} Path={Path} StatusCode={StatusCode} ElapsedMs={ElapsedMs} TraceId={TraceId} Cancelled={Cancelled}",
                contexto.Request.Method,
                contexto.Request.Path.Value,
                codigoStatus,
                Math.Round(duracaoMilissegundos, 2),
                Activity.Current?.TraceId.ToString(),
                requisicaoCancelada);
        }
    }
}
