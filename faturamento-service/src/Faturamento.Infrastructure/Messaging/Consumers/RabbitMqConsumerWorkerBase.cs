using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Faturamento.Infrastructure.Messaging;

public abstract class RabbitMqConsumerWorkerBase : BackgroundService
{
    private readonly RabbitMqConnectionManager _gerenciadorConexao;
    private readonly IRabbitMqPublisher _publicador;
    private readonly IServiceScopeFactory _fabricaEscopos;
    private readonly RabbitMqSettings _configuracoes;
    private readonly ILogger _logger;

    protected RabbitMqConsumerWorkerBase(
        RabbitMqConnectionManager gerenciadorConexao,
        IServiceScopeFactory fabricaEscopos,
        RabbitMqSettings configuracoes,
        ILogger logger,
        IRabbitMqPublisher? publicador = null)
    {
        ArgumentNullException.ThrowIfNull(gerenciadorConexao);
        ArgumentNullException.ThrowIfNull(fabricaEscopos);
        ArgumentNullException.ThrowIfNull(configuracoes);
        ArgumentNullException.ThrowIfNull(logger);
        _gerenciadorConexao = gerenciadorConexao;
        _publicador = publicador ?? gerenciadorConexao;
        _fabricaEscopos = fabricaEscopos;
        _configuracoes = configuracoes;
        _logger = logger;
    }

    protected abstract string FilaPrincipal { get; }

    protected abstract Task<DecisaoConsumo> ProcessarNoEscopoAsync(
        IServiceProvider provedor,
        MensagemEntregue mensagemEntregue,
        CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuracoes.Habilitado)
        {
            _logger.LogInformation(
                "Consumidor RabbitMQ desabilitado por configuração (RabbitMq:Enabled=false). Queue={Queue}",
                FilaPrincipal);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            IChannel? canal = null;
            try
            {
                var conexao = await _gerenciadorConexao.ObterConexaoAsync(stoppingToken)
                    .ConfigureAwait(false);
                canal = await conexao.CreateChannelAsync(cancellationToken: stoppingToken)
                    .ConfigureAwait(false);
                await MessagingTopology.DeclararTopologiaAsync(canal, stoppingToken)
                    .ConfigureAwait(false);
                await canal.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: _configuracoes.PrefetchCount,
                    global: false,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                var encerrado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                canal.ChannelShutdownAsync += (_, _) =>
                {
                    encerrado.TrySetResult();
                    return Task.CompletedTask;
                };

                var consumidor = new AsyncEventingBasicConsumer(canal);
                consumidor.ReceivedAsync += async (_, entrega) =>
                    await TratarEntregaAsync(canal, entrega, stoppingToken).ConfigureAwait(false);

                await canal.BasicConsumeAsync(
                    queue: FilaPrincipal,
                    autoAck: false,
                    consumer: consumidor,
                    cancellationToken: stoppingToken).ConfigureAwait(false);

                _logger.LogInformation(
                    "Consumidor RabbitMQ iniciado. Queue={Queue} PrefetchCount={PrefetchCount}",
                    FilaPrincipal,
                    _configuracoes.PrefetchCount);

                await encerrado.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception excecao)
            {
                _logger.LogWarning(
                    "Consumidor RabbitMQ desconectado; tentando reconectar. Queue={Queue} ExceptionType={ExceptionType}",
                    FilaPrincipal,
                    excecao.GetType().Name);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                if (canal is not null)
                {
                    try
                    {
                        await canal.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Canal já descartado durante shutdown ou reconexão.
                    }
                }
            }
        }
    }

    public async Task DespacharEntregaAsync(
        MensagemEntregue mensagemEntregue,
        string correlationId,
        Func<CancellationToken, ValueTask> confirmarAsync,
        Func<CancellationToken, ValueTask> rejeitarComRequeueAsync,
        CancellationToken stoppingToken)
    {
        using var escopo = _fabricaEscopos.CreateScope();

        try
        {
            var decisao = await ProcessarNoEscopoAsync(
                escopo.ServiceProvider,
                mensagemEntregue,
                stoppingToken).ConfigureAwait(false);

            switch (decisao.Acao)
            {
                case AcaoConsumo.Confirmar:
                case AcaoConsumo.Duplicada:
                    await confirmarAsync(stoppingToken).ConfigureAwait(false);
                    break;

                case AcaoConsumo.Retentar:
                    await PublicarEncaminhamentoAsync(
                        MessagingTopology.ExchangeRetry,
                        decisao.FilaDestino!,
                        mensagemEntregue,
                        correlationId,
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            [MessagingTelemetry.CabecalhoRetryCount] = decisao.ProximaTentativa,
                            [MessagingTelemetry.CabecalhoOriginalRoutingKey] = mensagemEntregue.ChaveRoteamento,
                        },
                        stoppingToken).ConfigureAwait(false);
                    await confirmarAsync(stoppingToken).ConfigureAwait(false);
                    break;

                case AcaoConsumo.EnviarDlq:
                    await PublicarEncaminhamentoAsync(
                        MessagingTopology.ExchangeDlx,
                        decisao.FilaDestino!,
                        mensagemEntregue,
                        correlationId,
                        new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            [MessagingTelemetry.CabecalhoDeathReason] = decisao.Motivo ?? "unknown",
                            [MessagingTelemetry.CabecalhoOriginalRoutingKey] = mensagemEntregue.ChaveRoteamento,
                        },
                        stoppingToken).ConfigureAwait(false);
                    await confirmarAsync(stoppingToken).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Não confirma entrega interrompida no shutdown para permitir redelivery seguro.
        }
        catch (Exception excecao)
        {
            _logger.LogError(
                "Erro inesperado ao despachar entrega RabbitMQ; aplicando NACK com requeue. Queue={Queue} ExceptionType={ExceptionType}",
                FilaPrincipal,
                excecao.GetType().Name);
            await rejeitarComRequeueAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task TratarEntregaAsync(
        IChannel canal,
        BasicDeliverEventArgs entrega,
        CancellationToken stoppingToken)
    {
        var corpoJson = Encoding.UTF8.GetString(entrega.Body.Span);
        var cabecalhos = entrega.BasicProperties.Headers is not null
            ? new Dictionary<string, object?>(entrega.BasicProperties.Headers, StringComparer.Ordinal)
            : new Dictionary<string, object?>(StringComparer.Ordinal);
        var mensagemId = entrega.BasicProperties.MessageId ?? string.Empty;
        var tipoEvento = entrega.BasicProperties.Type ?? entrega.RoutingKey;
        var correlationId = entrega.BasicProperties.CorrelationId
            ?? MessagingTelemetry.LerCabecalhoTexto(cabecalhos, MessagingTelemetry.CabecalhoCorrelationId)
            ?? Guid.NewGuid().ToString("D");
        cabecalhos[MessagingTelemetry.CabecalhoCorrelationId] = correlationId;

        var mensagemEntregue = new MensagemEntregue(
            mensagemId,
            tipoEvento,
            entrega.RoutingKey,
            corpoJson,
            cabecalhos);

        await DespacharEntregaAsync(
            mensagemEntregue,
            correlationId,
            ct => canal.BasicAckAsync(entrega.DeliveryTag, multiple: false, ct),
            ct => canal.BasicNackAsync(entrega.DeliveryTag, multiple: false, requeue: true, ct),
            stoppingToken).ConfigureAwait(false);
    }

    private Task PublicarEncaminhamentoAsync(
        string exchange,
        string routingKey,
        MensagemEntregue original,
        string correlationId,
        IDictionary<string, object?> cabecalhosExtras,
        CancellationToken cancellationToken)
    {
        var guid = Guid.TryParse(original.MensagemId, out var parsed) && parsed != Guid.Empty
            ? parsed
            : Guid.NewGuid();
        var traceParent = MessagingTelemetry.LerCabecalhoTexto(
            original.Cabecalhos,
            MessagingTelemetry.CabecalhoTraceParent);
        var traceState = MessagingTelemetry.LerCabecalhoTexto(
            original.Cabecalhos,
            MessagingTelemetry.CabecalhoTraceState);

        return _publicador.PublicarEmExchangeAsync(
            exchange,
            routingKey,
            new PublicacaoAmqp(
                guid,
                original.TipoEvento,
                routingKey,
                original.CorpoJson,
                correlationId,
                traceParent,
                traceState,
                cabecalhosExtras),
            cancellationToken);
    }
}
