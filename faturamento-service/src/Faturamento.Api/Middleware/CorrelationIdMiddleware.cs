using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Faturamento.Api.Middleware;

public sealed partial class CorrelationIdMiddleware
{
    public const string NomeCabecalho = "X-Correlation-ID";

    private readonly RequestDelegate _proximo;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate proximo, ILogger<CorrelationIdMiddleware> logger)
    {
        _proximo = proximo;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext contexto)
    {
        var correlationId = ResolverCorrelationId(contexto);
        contexto.TraceIdentifier = correlationId;
        contexto.Response.Headers[NomeCabecalho] = correlationId;
        Activity.Current?.SetTag("correlation.id", correlationId);

        using (_logger.BeginScope(new Dictionary<string, object>
        {
            ["Service"] = "faturamento-service",
            ["CorrelationId"] = correlationId,
        }))
        {
            await _proximo(contexto).ConfigureAwait(false);
        }
    }

    private static string ResolverCorrelationId(HttpContext contexto)
    {
        if (contexto.Request.Headers.TryGetValue(NomeCabecalho, out var valores) &&
            valores.Count == 1)
        {
            var candidato = valores[0];
            if (!string.IsNullOrEmpty(candidato) &&
                candidato.Length <= 128 &&
                CorrelationIdValido().IsMatch(candidato))
            {
                return candidato;
            }
        }

        var traceId = Activity.Current?.TraceId.ToString();
        return string.IsNullOrWhiteSpace(traceId) || traceId.All(caractere => caractere == '0')
            ? Guid.NewGuid().ToString("N")
            : traceId;
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex CorrelationIdValido();
}
