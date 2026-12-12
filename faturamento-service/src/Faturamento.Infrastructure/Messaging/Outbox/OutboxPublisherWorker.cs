using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faturamento.Infrastructure.Messaging;

public sealed class OutboxPublisherWorker : BackgroundService
{
    public const int MaximoTentativasOutbox = 10;

    private readonly IOutboxStore _outbox;
    private readonly IRabbitMqPublisher _publicador;
    private readonly RabbitMqSettings _configuracoes;
    private readonly ILogger<OutboxPublisherWorker> _logger;

    public OutboxPublisherWorker(
        IOutboxStore outbox,
        IRabbitMqPublisher publicador,
        RabbitMqSettings configuracoes,
        ILogger<OutboxPublisherWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(publicador);
        ArgumentNullException.ThrowIfNull(configuracoes);
        ArgumentNullException.ThrowIfNull(logger);
        _outbox = outbox;
        _publicador = publicador;
        _configuracoes = configuracoes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuracoes.Habilitado)
        {
            _logger.LogInformation("OutboxPublisherWorker desabilitado por configuração (RabbitMq:Enabled=false).");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var publicadas = await ProcessarLoteAsync(stoppingToken).ConfigureAwait(false);
                if (publicadas == 0)
                {
                    await Task.Delay(_configuracoes.IntervaloPollingOutbox, stoppingToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception excecao)
            {
                _logger.LogWarning(
                    "Falha no ciclo do OutboxPublisherWorker. ExceptionType={ExceptionType}",
                    excecao.GetType().Name);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public async Task<int> ProcessarLoteAsync(CancellationToken cancellationToken)
    {
        var pendentes = await _outbox.ContarPendentesAsync(cancellationToken).ConfigureAwait(false);
        MessagingTelemetry.AtualizarOutboxPendentes(pendentes);

        var lote = await _outbox.ReservarLotePendenteAsync(
            _configuracoes.TamanhoLoteOutbox,
            cancellationToken).ConfigureAwait(false);
        if (lote.Count == 0)
        {
            return 0;
        }

        var publicadas = 0;
        foreach (var mensagem in lote)
        {
            using var atividade = MessagingTelemetry.IniciarAtividadeProdutor(
                MessagingTopology.ExchangeEventos,
                mensagem.TipoEvento,
                mensagem.Id,
                mensagem.CorrelationId,
                mensagem.TraceParent,
                mensagem.TraceState);
            using var escopoLog = _logger.BeginScope(new Dictionary<string, object>
            {
                ["Service"] = "faturamento-service",
                ["CorrelationId"] = mensagem.CorrelationId,
                ["MessageId"] = mensagem.Id,
                ["RoutingKey"] = mensagem.ChaveRoteamento,
                ["TraceId"] = atividade?.TraceId.ToString() ?? string.Empty,
            });

            var cronometro = Stopwatch.StartNew();
            try
            {
                var traceParent = atividade?.Id ?? mensagem.TraceParent;
                var traceState = atividade?.TraceStateString ?? mensagem.TraceState;

                await _publicador.PublicarEventoAsync(
                    new PublicacaoAmqp(
                        mensagem.Id,
                        mensagem.TipoEvento,
                        mensagem.ChaveRoteamento,
                        mensagem.Payload,
                        mensagem.CorrelationId,
                        traceParent,
                        traceState),
                    cancellationToken).ConfigureAwait(false);

                await _outbox.MarcarPublicadoAsync(mensagem.Id, cancellationToken)
                    .ConfigureAwait(false);
                MessagingTelemetry.RegistrarPublicacao(mensagem.TipoEvento, "published");
                publicadas++;

                _logger.LogInformation(
                    "Mensagem Outbox publicada no RabbitMQ. MessageId={MessageId} RoutingKey={RoutingKey} DurationMs={DurationMs}",
                    mensagem.Id,
                    mensagem.ChaveRoteamento,
                    cronometro.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception excecao)
            {
                atividade?.SetStatus(ActivityStatusCode.Error, excecao.GetType().Name);
                var proximaTentativa = mensagem.Tentativas + 1;
                var falhaDefinitiva = proximaTentativa >= MaximoTentativasOutbox;
                var atraso = MessagingTopology.ObterAtrasoOutbox(proximaTentativa);

                await _outbox.RegistrarFalhaPublicacaoAsync(
                    mensagem.Id,
                    proximaTentativa,
                    atraso,
                    excecao.GetType().Name,
                    falhaDefinitiva,
                    CancellationToken.None).ConfigureAwait(false);

                MessagingTelemetry.RegistrarPublicacao(
                    mensagem.TipoEvento,
                    falhaDefinitiva ? "failed" : "retry");
                _logger.LogWarning(
                    "Falha ao publicar mensagem Outbox. MessageId={MessageId} RoutingKey={RoutingKey} Attempt={Attempt} Definitive={Definitive} ExceptionType={ExceptionType}",
                    mensagem.Id,
                    mensagem.ChaveRoteamento,
                    proximaTentativa,
                    falhaDefinitiva,
                    excecao.GetType().Name);
            }
        }

        var restantes = await _outbox.ContarPendentesAsync(cancellationToken).ConfigureAwait(false);
        MessagingTelemetry.AtualizarOutboxPendentes(restantes);
        return publicadas;
    }
}
