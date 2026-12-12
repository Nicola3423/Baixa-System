using System.Text;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Faturamento.Infrastructure.Messaging;

public sealed class RabbitMqConnectionManager : IRabbitMqPublisher, IAsyncDisposable
{
    private readonly RabbitMqSettings _configuracoes;
    private readonly ILogger<RabbitMqConnectionManager> _logger;
    private readonly SemaphoreSlim _semaforoConexao = new(1, 1);
    private readonly SemaphoreSlim _semaforoPublicacao = new(1, 1);

    private IConnection? _conexao;
    private IChannel? _canalPublicacao;
    private bool _topologiaDeclarada;

    public RabbitMqConnectionManager(
        RabbitMqSettings configuracoes,
        ILogger<RabbitMqConnectionManager> logger)
    {
        ArgumentNullException.ThrowIfNull(configuracoes);
        ArgumentNullException.ThrowIfNull(logger);
        _configuracoes = configuracoes;
        _logger = logger;
    }

    public bool Habilitado => _configuracoes.Habilitado;

    public async Task<bool> EstaSaudavelAsync(CancellationToken cancellationToken)
    {
        if (!_configuracoes.Habilitado)
        {
            return true;
        }

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(_configuracoes.TempoLimiteOperacao);

        try
        {
            var conexao = await ObterConexaoAsync(tempoLimite.Token).ConfigureAwait(false);
            return conexao.IsOpen;
        }
        catch (Exception excecao) when (
            excecao is BrokerUnreachableException or AlreadyClosedException or
                OperationCanceledException or TimeoutException or IOException)
        {
            _logger.LogWarning(
                "Probe RabbitMQ indisponível. ExceptionType={ExceptionType}",
                excecao.GetType().Name);
            return false;
        }
    }

    public async Task<IConnection> ObterConexaoAsync(CancellationToken cancellationToken)
    {
        if (_conexao is { IsOpen: true })
        {
            return _conexao;
        }

        await _semaforoConexao.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_conexao is { IsOpen: true })
            {
                return _conexao;
            }

            if (_conexao is not null)
            {
                await _conexao.DisposeAsync().ConfigureAwait(false);
                _conexao = null;
            }

            var fabrica = new ConnectionFactory
            {
                Uri = new Uri(_configuracoes.StringConexao),
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                RequestedConnectionTimeout = _configuracoes.TempoLimiteOperacao,
                ClientProvidedName = "faturamento-service",
            };

            _conexao = await fabrica.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
            _topologiaDeclarada = false;
            return _conexao;
        }
        finally
        {
            _semaforoConexao.Release();
        }
    }

    public async Task GarantirTopologiaAsync(CancellationToken cancellationToken)
    {
        if (_topologiaDeclarada && _conexao is { IsOpen: true })
        {
            return;
        }

        var conexao = await ObterConexaoAsync(cancellationToken).ConfigureAwait(false);
        await using var canal = await conexao.CreateChannelAsync(
            cancellationToken: cancellationToken).ConfigureAwait(false);
        await MessagingTopology.DeclararTopologiaAsync(canal, cancellationToken)
            .ConfigureAwait(false);
        _topologiaDeclarada = true;
    }

    public Task PublicarEventoAsync(
        PublicacaoAmqp publicacao,
        CancellationToken cancellationToken) =>
        PublicarEmExchangeAsync(
            MessagingTopology.ExchangeEventos,
            publicacao.ChaveRoteamento,
            publicacao,
            cancellationToken);

    public async Task PublicarEmExchangeAsync(
        string exchange,
        string routingKey,
        PublicacaoAmqp publicacao,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publicacao);

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(_configuracoes.TempoLimiteOperacao);

        await _semaforoPublicacao.WaitAsync(tempoLimite.Token).ConfigureAwait(false);
        try
        {
            var canal = await ObterCanalPublicacaoAsync(tempoLimite.Token).ConfigureAwait(false);
            var propriedades = CriarPropriedades(publicacao);
            var corpo = Encoding.UTF8.GetBytes(publicacao.Payload);

            await canal.BasicPublishAsync(
                exchange: exchange,
                routingKey: routingKey,
                mandatory: false,
                basicProperties: propriedades,
                body: corpo,
                cancellationToken: tempoLimite.Token).ConfigureAwait(false);
        }
        catch
        {
            await DescartarCanalPublicacaoAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _semaforoPublicacao.Release();
        }
    }

    public static BasicProperties CriarPropriedades(PublicacaoAmqp publicacao)
    {
        var cabecalhos = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MessagingTelemetry.CabecalhoCorrelationId] = publicacao.CorrelationId,
        };

        if (!string.IsNullOrWhiteSpace(publicacao.TraceParent))
        {
            cabecalhos[MessagingTelemetry.CabecalhoTraceParent] = publicacao.TraceParent;
        }

        if (!string.IsNullOrWhiteSpace(publicacao.TraceState))
        {
            cabecalhos[MessagingTelemetry.CabecalhoTraceState] = publicacao.TraceState;
        }

        if (publicacao.CabecalhosExtras is not null)
        {
            foreach (var par in publicacao.CabecalhosExtras)
            {
                cabecalhos[par.Key] = par.Value;
            }
        }

        return new BasicProperties
        {
            MessageId = publicacao.MensagemId.ToString("D"),
            Type = publicacao.TipoEvento,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            CorrelationId = publicacao.CorrelationId,
            Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
            Headers = cabecalhos,
        };
    }

    public async ValueTask DisposeAsync()
    {
        await DescartarCanalPublicacaoAsync().ConfigureAwait(false);
        if (_conexao is not null)
        {
            await _conexao.DisposeAsync().ConfigureAwait(false);
            _conexao = null;
        }

        _semaforoConexao.Dispose();
        _semaforoPublicacao.Dispose();
    }

    private async Task<IChannel> ObterCanalPublicacaoAsync(CancellationToken cancellationToken)
    {
        if (_canalPublicacao is { IsOpen: true })
        {
            return _canalPublicacao;
        }

        await DescartarCanalPublicacaoAsync().ConfigureAwait(false);
        var conexao = await ObterConexaoAsync(cancellationToken).ConfigureAwait(false);
        var opcoesCanal = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);
        _canalPublicacao = await conexao.CreateChannelAsync(opcoesCanal, cancellationToken)
            .ConfigureAwait(false);

        if (!_topologiaDeclarada)
        {
            await MessagingTopology.DeclararTopologiaAsync(_canalPublicacao, cancellationToken)
                .ConfigureAwait(false);
            _topologiaDeclarada = true;
        }

        return _canalPublicacao;
    }

    private async Task DescartarCanalPublicacaoAsync()
    {
        if (_canalPublicacao is not null)
        {
            try
            {
                await _canalPublicacao.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Canal já fechado ou descartado durante reconexão.
            }

            _canalPublicacao = null;
        }
    }
}
