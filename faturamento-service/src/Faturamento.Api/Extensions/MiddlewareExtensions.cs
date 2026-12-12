using Faturamento.Api.Configuration;
using Faturamento.Api.Errors;
using Faturamento.Api.Middleware;

namespace Faturamento.Api.Extensions;

internal static class MiddlewareExtensions
{
    public static WebApplication ConfigurarPipelineHttp(this WebApplication app)
    {
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseMiddleware<RequestLoggingMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages(TratarStatusVazioAsync);
        app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapPrometheusScrapingEndpoint()
            .RequireAuthorization(GatewayAuthSettings.NomePolitica);
        return app;
    }

    private static async Task TratarStatusVazioAsync(
        Microsoft.AspNetCore.Diagnostics.StatusCodeContext contextoStatus)
    {
        var resposta = contextoStatus.HttpContext.Response;
        if (resposta.HasStarted || resposta.ContentLength.HasValue || !string.IsNullOrEmpty(resposta.ContentType))
        {
            return;
        }

        var (titulo, detalhe, codigoErro) = resposta.StatusCode switch
        {
            StatusCodes.Status404NotFound =>
                ("Rota não encontrada", "A rota solicitada não existe.", "route.not_found"),
            StatusCodes.Status405MethodNotAllowed =>
                ("Método não permitido", "O método HTTP não é permitido para esta rota.", "route.method_not_allowed"),
            _ => ("Falha na requisição", "A requisição não pôde ser processada.", "request.failed"),
        };

        await ApiProblemDetails.EscreverAsync(
            contextoStatus.HttpContext,
            resposta.StatusCode,
            titulo,
            detalhe,
            codigoErro).ConfigureAwait(false);
    }
}
