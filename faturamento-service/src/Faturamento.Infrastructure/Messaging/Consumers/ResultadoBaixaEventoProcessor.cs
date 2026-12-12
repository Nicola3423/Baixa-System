using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Faturamento.Infrastructure.Messaging;

public sealed class ResultadoBaixaEventoProcessor
{
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    private readonly IResultadoBaixaEventoHandler _handler;
    private readonly RabbitMqSettings _configuracoes;
    private readonly ILogger<ResultadoBaixaEventoProcessor> _logger;

    public ResultadoBaixaEventoProcessor(
        IResultadoBaixaEventoHandler handler,
        RabbitMqSettings configuracoes,
        ILogger<ResultadoBaixaEventoProcessor> logger)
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

        var fila = MessagingTopology.FilaBaixaResultado;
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
            ["Service"] = "faturamento-service",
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

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(_configuracoes.TempoLimiteConsumo);

        try
        {
            ResultadoProcessamentoEvento resultado;
            if (string.Equals(tipoEvento, MessagingTopology.RkBaixaConfirmada, StringComparison.Ordinal))
            {
                var eventoConfirmado = Desserializar<BaixaEstoqueConfirmadaEvento>(mensagem.CorpoJson);
                if (eventoConfirmado is null || eventoConfirmado.OperacaoId == Guid.Empty)
                {
                    return FinalizarDlq(fila, tipoEvento, "invalid_payload", cronometro, atividade);
                }

                resultado = await _handler.ProcessarConfirmacaoAsync(
                    mensagemGuid,
                    eventoConfirmado,
                    correlationId,
                    atividade?.Id ?? MessagingTelemetry.LerCabecalhoTexto(mensagem.Cabecalhos, MessagingTelemetry.CabecalhoTraceParent),
                    atividade?.TraceStateString ?? MessagingTelemetry.LerCabecalhoTexto(mensagem.Cabecalhos, MessagingTelemetry.CabecalhoTraceState),
                    tempoLimite.Token).ConfigureAwait(false);
            }
            else if (string.Equals(tipoEvento, MessagingTopology.RkBaixaRejeitada, StringComparison.Ordinal))
            {
                var eventoRejeitado = Desserializar<BaixaEstoqueRejeitadaEvento>(mensagem.CorpoJson);
                if (eventoRejeitado is null || eventoRejeitado.OperacaoId == Guid.Empty)
                {
                    return FinalizarDlq(fila, tipoEvento, "invalid_payload", cronometro, atividade);
                }

                resultado = await _handler.ProcessarRejeicaoAsync(
                    mensagemGuid,
                    eventoRejeitado,
                    correlationId,
                    tempoLimite.Token).ConfigureAwait(false);
            }
            else
            {
                return FinalizarDlq(fila, tipoEvento, "unsupported_event_type", cronometro, atividade);
            }

            if (resultado.Status == StatusProcessamentoResultado.Duplicada)
            {
                MessagingTelemetry.RegistrarConsumo(fila, tipoEvento, "duplicate", cronometro.Elapsed.TotalSeconds);
                _logger.LogInformation(
                    "Evento de resultado duplicado ignorado via Inbox. MessageId={MessageId} DurationMs={DurationMs}",
                    mensagemGuid,
                    cronometro.Elapsed.TotalMilliseconds);
                return new DecisaoConsumo(AcaoConsumo.Duplicada);
            }

            if (resultado.Status == StatusProcessamentoResultado.Processada)
            {
                MessagingTelemetry.RegistrarConsumo(fila, tipoEvento, "ack", cronometro.Elapsed.TotalSeconds);
                _logger.LogInformation(
                    "Evento de resultado da baixa processado com sucesso. MessageId={MessageId} EventType={EventType} DurationMs={DurationMs}",
                    mensagemGuid,
                    tipoEvento,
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
        catch (JsonException)
        {
            return FinalizarDlq(fila, tipoEvento, "invalid_json", cronometro, atividade);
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

    private static T? Desserializar<T>(string corpoJson) =>
        JsonSerializer.Deserialize<T>(corpoJson, OpcoesJson);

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
            "Reenfileirando resultado de baixa para retry. Queue={Queue} RetryQueue={RetryQueue} NextAttempt={NextAttempt} Reason={Reason} DurationMs={DurationMs}",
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
            "Encaminhando evento para Dead-Letter Queue. Queue={Queue} Dlq={Dlq} Reason={Reason} DurationMs={DurationMs}",
            fila,
            dlq,
            motivo,
            cronometro.Elapsed.TotalMilliseconds);
        return new DecisaoConsumo(AcaoConsumo.EnviarDlq, dlq, Motivo: motivo);
    }
}
