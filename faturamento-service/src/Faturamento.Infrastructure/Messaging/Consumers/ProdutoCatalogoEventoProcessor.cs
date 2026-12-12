using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Faturamento.Infrastructure.Messaging;

public sealed class ProdutoCatalogoEventoProcessor
{
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    private readonly IProdutoCatalogoEventoHandler _handler;
    private readonly RabbitMqSettings _configuracoes;
    private readonly ILogger<ProdutoCatalogoEventoProcessor> _logger;

    public ProdutoCatalogoEventoProcessor(
        IProdutoCatalogoEventoHandler handler,
        RabbitMqSettings configuracoes,
        ILogger<ProdutoCatalogoEventoProcessor> logger)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(configuracoes);
        ArgumentNullException.ThrowIfNull(logger);
        _handler = handler;
        _configuracoes = configuracoes;
        _logger = logger;
    }

    public async Task<DecisaoConsumo> ProcessarAsync(
        MensagemEntregue entrega,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entrega);

        var cronometro = Stopwatch.StartNew();
        var correlationId = MessagingTelemetry.LerCabecalhoTexto(
            entrega.Cabecalhos,
            MessagingTelemetry.CabecalhoCorrelationId) ?? Guid.NewGuid().ToString("D");
        var tentativasAnteriores = MessagingTelemetry.LerContadorRetry(entrega.Cabecalhos);
        var tipoEvento = ResolverTipoEvento(entrega);

        using var atividade = MessagingTelemetry.IniciarAtividadeConsumidor(
            MessagingTopology.FilaProdutosCatalogo,
            tipoEvento,
            entrega.MensagemId,
            correlationId,
            entrega.Cabecalhos);

        if (!Guid.TryParse(entrega.MensagemId, out var mensagemId) || mensagemId == Guid.Empty)
        {
            return EnviarDlq("invalid_message_id", tipoEvento, cronometro, atividade);
        }

        if (tipoEvento is not MessagingTopology.RkProdutoCriado
            and not MessagingTopology.RkProdutoAtualizado
            and not MessagingTopology.RkProdutoRemovido)
        {
            return EnviarDlq("unsupported_event_type", tipoEvento, cronometro, atividade);
        }

        ProdutoDominioEvento? evento;
        try
        {
            evento = JsonSerializer.Deserialize<ProdutoDominioEvento>(entrega.CorpoJson, OpcoesJson);
        }
        catch (JsonException)
        {
            return EnviarDlq("invalid_json", tipoEvento, cronometro, atividade);
        }

        if (evento is null ||
            evento.ProdutoId == Guid.Empty ||
            string.IsNullOrWhiteSpace(evento.Codigo) ||
            string.IsNullOrWhiteSpace(evento.Descricao) ||
            evento.Versao <= 0)
        {
            return EnviarDlq("invalid_payload", tipoEvento, cronometro, atividade);
        }

        using var limiteConsumo = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limiteConsumo.CancelAfter(_configuracoes.TempoLimiteConsumo);

        try
        {
            var resultado = await _handler.ProcessarAsync(
                mensagemId,
                tipoEvento,
                evento,
                correlationId,
                limiteConsumo.Token).ConfigureAwait(false);

            if (resultado.Status == StatusProcessamentoResultado.Processada)
            {
                MessagingTelemetry.RegistrarConsumo(
                    MessagingTopology.FilaProdutosCatalogo,
                    tipoEvento,
                    "ack",
                    cronometro.Elapsed.TotalSeconds);
                return new DecisaoConsumo(AcaoConsumo.Confirmar, Motivo: resultado.Motivo);
            }

            if (resultado.Status == StatusProcessamentoResultado.Duplicada)
            {
                MessagingTelemetry.RegistrarConsumo(
                    MessagingTopology.FilaProdutosCatalogo,
                    tipoEvento,
                    "duplicate",
                    cronometro.Elapsed.TotalSeconds);
                return new DecisaoConsumo(AcaoConsumo.Duplicada, Motivo: "duplicate");
            }

            return DecidirRetryOuDlq(
                tentativasAnteriores,
                resultado.Motivo ?? "transient_failure",
                tipoEvento,
                cronometro,
                atividade);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Timeout ao sincronizar produto no catálogo CQRS. MessageId={MessageId} CorrelationId={CorrelationId}",
                mensagemId,
                correlationId);
            return DecidirRetryOuDlq(
                tentativasAnteriores,
                "consumer_timeout",
                tipoEvento,
                cronometro,
                atividade);
        }
        catch (Exception excecao) when (excecao is not OperationCanceledException)
        {
            _logger.LogWarning(
                "Erro ao processar evento de produto no catálogo CQRS. MessageId={MessageId} CorrelationId={CorrelationId} ExceptionType={ExceptionType}",
                mensagemId,
                correlationId,
                excecao.GetType().Name);
            return DecidirRetryOuDlq(
                tentativasAnteriores,
                excecao.GetType().Name,
                tipoEvento,
                cronometro,
                atividade);
        }
    }

    private static string ResolverTipoEvento(MensagemEntregue entrega)
    {
        if (!string.IsNullOrWhiteSpace(entrega.TipoEvento))
        {
            return entrega.TipoEvento;
        }

        return MessagingTelemetry.LerCabecalhoTexto(
            entrega.Cabecalhos,
            MessagingTelemetry.CabecalhoOriginalRoutingKey) ?? entrega.ChaveRoteamento;
    }

    private DecisaoConsumo DecidirRetryOuDlq(
        int tentativasAnteriores,
        string motivo,
        string tipoEvento,
        Stopwatch cronometro,
        Activity? atividade)
    {
        if (MessagingTopology.DeveEnviarParaDlq(tentativasAnteriores, _configuracoes.MaximoRetentativas))
        {
            return EnviarDlq($"retries_exhausted:{motivo}", tipoEvento, cronometro, atividade);
        }

        var proximaTentativa = tentativasAnteriores + 1;
        var filaRetry = MessagingTopology.ObterNomeFilaRetry(
            MessagingTopology.FilaProdutosCatalogo,
            proximaTentativa);
        MessagingTelemetry.RegistrarConsumo(
            MessagingTopology.FilaProdutosCatalogo,
            tipoEvento,
            "retry",
            cronometro.Elapsed.TotalSeconds);
        return new DecisaoConsumo(AcaoConsumo.Retentar, filaRetry, proximaTentativa, motivo);
    }

    private static DecisaoConsumo EnviarDlq(
        string motivo,
        string tipoEvento,
        Stopwatch cronometro,
        Activity? atividade)
    {
        atividade?.SetStatus(ActivityStatusCode.Error, motivo);
        MessagingTelemetry.RegistrarConsumo(
            MessagingTopology.FilaProdutosCatalogo,
            tipoEvento,
            "dlq",
            cronometro.Elapsed.TotalSeconds);
        MessagingTelemetry.RegistrarDlq(MessagingTopology.FilaProdutosCatalogo, motivo);
        return new DecisaoConsumo(
            AcaoConsumo.EnviarDlq,
            MessagingTopology.ObterNomeDlq(MessagingTopology.FilaProdutosCatalogo),
            Motivo: motivo);
    }
}
