using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;

namespace Faturamento.Infrastructure.Messaging;

public static class MessagingTelemetry
{
    public const string NomeFonteAtividade = "Korp.Messaging";
    public const string NomeMedidor = "Korp.Messaging";

    public const string CabecalhoCorrelationId = "X-Correlation-ID";
    public const string CabecalhoTraceParent = "traceparent";
    public const string CabecalhoTraceState = "tracestate";
    public const string CabecalhoRetryCount = "x-retry-count";
    public const string CabecalhoDeathReason = "x-death-reason";
    public const string CabecalhoOriginalRoutingKey = "x-original-routing-key";

    public static readonly ActivitySource FonteAtividade = new(NomeFonteAtividade);

    private static readonly Meter Medidor = new(NomeMedidor);
    private static readonly Counter<long> ContadorPublicadas = Medidor.CreateCounter<long>(
        "korp.messaging.published",
        unit: "{message}",
        description: "Mensagens publicadas no RabbitMQ a partir do Outbox.");
    private static readonly Counter<long> ContadorConsumidas = Medidor.CreateCounter<long>(
        "korp.messaging.consumed",
        unit: "{message}",
        description: "Mensagens processadas pelos consumidores RabbitMQ.");
    private static readonly Histogram<double> HistogramaDuracao = Medidor.CreateHistogram<double>(
        "korp.messaging.processing.duration",
        unit: "s",
        description: "Duração do processamento de mensagens RabbitMQ em segundos.");
    private static readonly Counter<long> ContadorDlq = Medidor.CreateCounter<long>(
        "korp.messaging.dlq",
        unit: "{message}",
        description: "Mensagens encaminhadas para Dead-Letter Queues.");

    private static long _outboxPendentes;

    private static readonly ObservableGauge<long> MedidorOutboxPendentes =
        Medidor.CreateObservableGauge(
            "korp.messaging.outbox.pending",
            () => new Measurement<long>(
                Interlocked.Read(ref _outboxPendentes),
                new KeyValuePair<string, object?>("service", "faturamento-service")),
            description: "Quantidade de mensagens pendentes no Transactional Outbox.");

    public static (string? TraceParent, string? TraceState, string CorrelationId) CapturarContextoAtual(
        string? correlationIdExplicito = null)
    {
        var atividade = Activity.Current;
        var correlation = !string.IsNullOrWhiteSpace(correlationIdExplicito)
            ? correlationIdExplicito.Trim()
            : atividade?.GetTagItem("correlation.id")?.ToString();

        if (string.IsNullOrWhiteSpace(correlation))
        {
            correlation = Guid.NewGuid().ToString("D");
        }

        return (atividade?.Id, atividade?.TraceStateString, correlation);
    }

    public static Activity? IniciarAtividadeProdutor(
        string destino,
        string tipoEvento,
        Guid mensagemId,
        string correlationId,
        string? traceParent,
        string? traceState)
    {
        var links = TentarExtrairContexto(traceParent, traceState, out var contextoOriginal)
            ? new[] { new ActivityLink(contextoOriginal) }
            : null;

        var atividade = FonteAtividade.StartActivity(
            $"publish {destino}",
            ActivityKind.Producer,
            parentContext: contextoOriginal,
            links: links);

        if (atividade is not null)
        {
            atividade.SetTag("messaging.system", "rabbitmq");
            atividade.SetTag("messaging.destination.name", destino);
            atividade.SetTag("messaging.operation.type", "publish");
            atividade.SetTag("messaging.message.id", mensagemId.ToString("D"));
            atividade.SetTag("messaging.event_type", tipoEvento);
            atividade.SetTag("correlation.id", correlationId);
        }

        return atividade;
    }

    public static Activity? IniciarAtividadeConsumidor(
        string fila,
        string tipoEvento,
        string mensagemId,
        string correlationId,
        IDictionary<string, object?>? cabecalhos)
    {
        var traceParent = LerCabecalhoTexto(cabecalhos, CabecalhoTraceParent);
        var traceState = LerCabecalhoTexto(cabecalhos, CabecalhoTraceState);
        TentarExtrairContexto(traceParent, traceState, out var contextoPai);

        var atividade = FonteAtividade.StartActivity(
            $"process {fila}",
            ActivityKind.Consumer,
            parentContext: contextoPai);

        if (atividade is not null)
        {
            atividade.SetTag("messaging.system", "rabbitmq");
            atividade.SetTag("messaging.destination.name", fila);
            atividade.SetTag("messaging.operation.type", "process");
            atividade.SetTag("messaging.message.id", mensagemId);
            atividade.SetTag("messaging.event_type", tipoEvento);
            atividade.SetTag("correlation.id", correlationId);
        }

        return atividade;
    }

    public static bool TentarExtrairContexto(
        string? traceParent,
        string? traceState,
        out ActivityContext contexto)
    {
        if (!string.IsNullOrWhiteSpace(traceParent) &&
            ActivityContext.TryParse(traceParent, traceState, isRemote: true, out contexto))
        {
            return true;
        }

        contexto = default;
        return false;
    }

    public static string? LerCabecalhoTexto(
        IDictionary<string, object?>? cabecalhos,
        string chave)
    {
        if (cabecalhos is null || !cabecalhos.TryGetValue(chave, out var valor) || valor is null)
        {
            return null;
        }

        return valor switch
        {
            string texto => texto,
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            ReadOnlyMemory<byte> memoria => Encoding.UTF8.GetString(memoria.Span),
            _ => Convert.ToString(valor, CultureInfo.InvariantCulture),
        };
    }

    public static int LerContadorRetry(IDictionary<string, object?>? cabecalhos)
    {
        if (cabecalhos is null || !cabecalhos.TryGetValue(CabecalhoRetryCount, out var valor) || valor is null)
        {
            return 0;
        }

        return valor switch
        {
            int inteiro when inteiro >= 0 => inteiro,
            long longo when longo is >= 0 and <= int.MaxValue => (int)longo,
            short curto when curto >= 0 => curto,
            byte byteValor => byteValor,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), out var lido) && lido >= 0 => lido,
            string texto when int.TryParse(texto, out var lido) && lido >= 0 => lido,
            _ => 0,
        };
    }

    public static void RegistrarPublicacao(string tipoEvento, string resultado) =>
        ContadorPublicadas.Add(
            1,
            new KeyValuePair<string, object?>("event_type", tipoEvento),
            new KeyValuePair<string, object?>("outcome", resultado));

    public static void RegistrarConsumo(string fila, string tipoEvento, string resultado, double duracaoSegundos)
    {
        ContadorConsumidas.Add(
            1,
            new KeyValuePair<string, object?>("queue", fila),
            new KeyValuePair<string, object?>("event_type", tipoEvento),
            new KeyValuePair<string, object?>("outcome", resultado));
        HistogramaDuracao.Record(
            duracaoSegundos,
            new KeyValuePair<string, object?>("queue", fila),
            new KeyValuePair<string, object?>("event_type", tipoEvento));
    }

    public static void RegistrarDlq(string fila, string motivo) =>
        ContadorDlq.Add(
            1,
            new KeyValuePair<string, object?>("queue", fila),
            new KeyValuePair<string, object?>("reason", motivo));

    public static void AtualizarOutboxPendentes(long quantidade)
    {
        _ = MedidorOutboxPendentes;
        Interlocked.Exchange(ref _outboxPendentes, Math.Max(0, quantidade));
    }
}
