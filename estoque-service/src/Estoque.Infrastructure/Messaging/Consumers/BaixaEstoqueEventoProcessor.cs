using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Estoque.Infrastructure.Messaging;

public sealed class BaixaEstoqueEventoProcessor
{
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    private readonly IEstoqueBaixaEventoHandler _handler;
    private readonly RabbitMqSettings _configuracoes;
    private readonly ILogger<BaixaEstoqueEventoProcessor> _logger;

    public BaixaEstoqueEventoProcessor(
        IEstoqueBaixaEventoHandler handler,
        RabbitMqSettings configuracoes,
        ILogger<BaixaEstoqueEventoProcessor> logger)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(configuracoes);
        ArgumentNullException.ThrowIfNull(logger);
        _handler = handler;
        _configuracoes = configuracoes;
        _logger = logger;
    }

    public async Task<DecisaoConsumo> ProcessarAsync(
        MensagemEntregue mensagem,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mensagem);

        var fila = MessagingTopology.FilaBaixaSolicitada;
        var tipoEvento = string.IsNullOrWhiteSpace(mensagem.TipoEvento)
            ? mensagem.ChaveRoteamento
            : mensagem.TipoEvento;
        var correlationId = MessagingTelemetry.LerCabecalhoTexto(
            mensagem.Cabecalhos,
            MessagingTelemetry.CabecalhoCorrelationId) ?? Guid.NewGuid().ToString("D");
        var tentativasAnteriores = MessagingTelemetry.LerContadorRetry(mensagem.Cabecalhos);
        var cronometro = Stopwatch.StartNew();

        using var atividade = MessagingTelemetry.IniciarAtividadeConsumidor(
            fila,
            tipoEvento,
            mensagem.MensagemId,
            correlationId,
            mensagem.Cabecalhos);
        using var escopoLog = _logger.BeginScope(new Dictionary<string, object>
        {
            ["Service"] = "estoque-service",
            ["Queue"] = fila,
            ["RoutingKey"] = mensagem.ChaveRoteamento,
            ["MessageId"] = mensagem.MensagemId,
            ["CorrelationId"] = correlationId,
            ["Attempt"] = tentativasAnteriores + 1,
            ["TraceId"] = atividade?.TraceId.ToString() ?? string.Empty,
        });

        if (!Guid.TryParse(mensagem.MensagemId, out var mensagemGuid) || mensagemGuid == Guid.Empty)
        {
            return FinalizarDlq(fila, tipoEvento, "invalid_message_id", cronometro, atividade);
        }

        BaixaEstoqueSolicitadaEvento? evento;
        try
        {
            evento = JsonSerializer.Deserialize<BaixaEstoqueSolicitadaEvento>(
                mensagem.CorpoJson,
                OpcoesJson);
        }
        catch (JsonException)
        {
            return FinalizarDlq(fila, tipoEvento, "invalid_json", cronometro, atividade);
        }

        if (evento is null || evento.OperacaoId == Guid.Empty)
        {
            return FinalizarDlq(fila, tipoEvento, "invalid_payload", cronometro, atividade);
        }

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(_configuracoes.TempoLimiteConsumo);

        try
        {
            var resultado = await _handler.ProcessarAsync(
                mensagemGuid,
                evento,
                correlationId,
                atividade?.Id ?? MessagingTelemetry.LerCabecalhoTexto(mensagem.Cabecalhos, MessagingTelemetry.CabecalhoTraceParent),
                atividade?.TraceStateString ?? MessagingTelemetry.LerCabecalhoTexto(mensagem.Cabecalhos, MessagingTelemetry.CabecalhoTraceState),
                tempoLimite.Token).ConfigureAwait(false);

            if (resultado.Status == StatusProcessamentoBaixa.Duplicada)
            {
                MessagingTelemetry.RegistrarConsumo(fila, tipoEvento, "duplicate", cronometro.Elapsed.TotalSeconds);
                _logger.LogInformation(
                    "Mensagem duplicada ignorada via Inbox. MessageId={MessageId} DurationMs={DurationMs}",
                    mensagemGuid,
                    cronometro.Elapsed.TotalMilliseconds);
                return new DecisaoConsumo(AcaoConsumo.Duplicada);
            }

            if (resultado.Status == StatusProcessamentoBaixa.Processada)
            {
                MessagingTelemetry.RegistrarConsumo(fila, tipoEvento, "ack", cronometro.Elapsed.TotalSeconds);
                _logger.LogInformation(
                    "Mensagem de baixa processada com sucesso. MessageId={MessageId} OperacaoId={OperacaoId} DurationMs={DurationMs}",
                    mensagemGuid,
                    evento.OperacaoId,
                    cronometro.Elapsed.TotalMilliseconds);
                return new DecisaoConsumo(AcaoConsumo.Confirmar);
            }

            return DecidirRetryOuDlq(
                fila,
                tipoEvento,
                tentativasAnteriores,
                resultado.Motivo ?? "transient_error",
                cronometro,
                atividade);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return DecidirRetryOuDlq(
                fila,
                tipoEvento,
                tentativasAnteriores,
                "consumer_timeout",
                cronometro,
                atividade);
        }
        catch (Exception excecao)
        {
            return DecidirRetryOuDlq(
                fila,
                tipoEvento,
                tentativasAnteriores,
                excecao.GetType().Name,
                cronometro,
                atividade);
        }
    }

    private DecisaoConsumo DecidirRetryOuDlq(
        string fila,
        string tipoEvento,
        int tentativasAnteriores,
        string motivo,
        Stopwatch cronometro,
        Activity? atividade)
    {
        atividade?.SetStatus(ActivityStatusCode.Error, motivo);
        if (MessagingTopology.DeveEnviarParaDlq(tentativasAnteriores, _configuracoes.MaximoRetentativas))
        {
            return FinalizarDlq(fila, tipoEvento, $"retries_exhausted:{motivo}", cronometro, atividade);
        }

        var proximaTentativa = tentativasAnteriores + 1;
        var filaRetry = MessagingTopology.ObterNomeFilaRetry(fila, proximaTentativa);
        MessagingTelemetry.RegistrarConsumo(fila, tipoEvento, "retry", cronometro.Elapsed.TotalSeconds);
        _logger.LogWarning(
            "Reenfileirando mensagem para retry. Queue={Queue} RetryQueue={RetryQueue} NextAttempt={NextAttempt} Reason={Reason} DurationMs={DurationMs}",
            fila,
            filaRetry,
            proximaTentativa,
            motivo,
            cronometro.Elapsed.TotalMilliseconds);
        return new DecisaoConsumo(AcaoConsumo.Retentar, filaRetry, proximaTentativa, motivo);
    }

    private DecisaoConsumo FinalizarDlq(
        string fila,
        string tipoEvento,
        string motivo,
        Stopwatch cronometro,
        Activity? atividade)
    {
        atividade?.SetStatus(ActivityStatusCode.Error, motivo);
        var dlq = MessagingTopology.ObterNomeDlq(fila);
        MessagingTelemetry.RegistrarConsumo(fila, tipoEvento, "dlq", cronometro.Elapsed.TotalSeconds);
        MessagingTelemetry.RegistrarDlq(fila, motivo);
        _logger.LogError(
            "Encaminhando mensagem para Dead-Letter Queue. Queue={Queue} Dlq={Dlq} Reason={Reason} DurationMs={DurationMs}",
            fila,
            dlq,
            motivo,
            cronometro.Elapsed.TotalMilliseconds);
        return new DecisaoConsumo(AcaoConsumo.EnviarDlq, dlq, Motivo: motivo);
    }
}
