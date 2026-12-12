using Faturamento.Infrastructure.HttpClients;
using Faturamento.Infrastructure.Messaging;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Faturamento.Api.Extensions;

internal static class ObservabilityExtensions
{
    public static ILoggingBuilder ConfigurarLogsEstruturados(this ILoggingBuilder logging)
    {
        logging.ClearProviders();
        logging.AddJsonConsole(opcoes =>
        {
            opcoes.IncludeScopes = true;
            opcoes.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
            opcoes.UseUtcTimestamp = true;
        });
        return logging;
    }

    public static IServiceCollection AdicionarObservabilidade(
        this IServiceCollection servicos,
        IConfiguration configuracao)
    {
        var endpointOtlp = ResolverEndpointOtlpOpcional(configuracao);

        servicos.AddOpenTelemetry()
            .ConfigureResource(recurso => recurso.AddService("faturamento-service"))
            .WithTracing(rastreamento =>
            {
                rastreamento
                    .AddSource(MessagingTelemetry.NomeFonteAtividade)
                    .AddAspNetCoreInstrumentation(opcoes =>
                        opcoes.Filter = contexto => contexto.Request.Path != "/metrics")
                    .AddHttpClientInstrumentation()
                    .AddNpgsql();
                if (endpointOtlp is not null)
                {
                    rastreamento.AddOtlpExporter(opcoes => opcoes.Endpoint = endpointOtlp);
                }
            })
            .WithMetrics(metricas =>
            {
                metricas
                    .AddAspNetCoreInstrumentation()
                    .AddMeter("Npgsql", EstoqueResiliencePolicy.NomeMedidor, MessagingTelemetry.NomeMedidor)
                    .AddPrometheusExporter();
                if (endpointOtlp is not null)
                {
                    metricas.AddOtlpExporter(opcoes => opcoes.Endpoint = endpointOtlp);
                }
            });

        return servicos;
    }

    private static Uri? ResolverEndpointOtlpOpcional(IConfiguration configuracao)
    {
        var valor = configuracao["OTEL_EXPORTER_OTLP_ENDPOINT"];
        if (string.IsNullOrWhiteSpace(valor))
        {
            return null;
        }

        if (!Uri.TryCreate(valor, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                "OTEL_EXPORTER_OTLP_ENDPOINT deve ser uma URL absoluta HTTP ou HTTPS.");
        }

        return endpoint;
    }
}
