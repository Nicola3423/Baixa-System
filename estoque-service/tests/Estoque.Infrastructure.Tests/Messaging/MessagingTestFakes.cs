using System.Text.Json;
using Estoque.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Estoque.Infrastructure.Tests.Messaging;

internal static class MessagingTestHelpers
{
    public static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    public static IConfiguration CriarConfiguracao(Dictionary<string, string?> valores) =>
        new ConfigurationBuilder().AddInMemoryCollection(valores).Build();

    public static RabbitMqSettings CriarSettings(bool habilitado, TimeSpan? timeoutConsumo = null) =>
        new(
            habilitado,
            RabbitMqSettings.StringConexaoPadraoLocal,
            10,
            TimeSpan.FromSeconds(5),
            timeoutConsumo ?? TimeSpan.FromSeconds(10),
            3,
            TimeSpan.FromMilliseconds(100),
            20);

    public static OutboxMensagemPendente CriarOutboxPendente(int tentativas) => new(
        Guid.NewGuid(),
        MessagingTopology.RkBaixaConfirmada,
        MessagingTopology.RkBaixaConfirmada,
        Guid.NewGuid(),
        "{}",
        "corr-outbox",
        null,
        null,
        tentativas,
        DateTimeOffset.UtcNow);

    public static MensagemEntregue CriarEntrega(string mensagemId, string corpo, int retryCount = 0) => new(
        mensagemId,
        MessagingTopology.RkBaixaSolicitada,
        MessagingTopology.RkBaixaSolicitada,
        corpo,
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MessagingTelemetry.CabecalhoCorrelationId] = "corr-delivery",
            [MessagingTelemetry.CabecalhoRetryCount] = retryCount,
        });
}

internal sealed class OutboxStoreFake : IOutboxStore
{
    public Queue<OutboxMensagemPendente> Pendentes { get; } = new();
    public List<Guid> Publicadas { get; } = [];
    public List<(Guid Id, int Tentativa, TimeSpan Atraso, string Erro, bool Definitiva)> Falhas { get; } = [];

    public Task<IReadOnlyList<OutboxMensagemPendente>> ReservarLotePendenteAsync(int limite, CancellationToken cancellationToken)
    {
        var lote = new List<OutboxMensagemPendente>();
        while (lote.Count < limite && Pendentes.Count > 0)
        {
            lote.Add(Pendentes.Dequeue());
        }

        return Task.FromResult<IReadOnlyList<OutboxMensagemPendente>>(lote);
    }

    public Task MarcarPublicadoAsync(Guid mensagemId, CancellationToken cancellationToken)
    {
        Publicadas.Add(mensagemId);
        return Task.CompletedTask;
    }

    public Task RegistrarFalhaPublicacaoAsync(
        Guid mensagemId,
        int novaContagemTentativas,
        TimeSpan atraso,
        string erro,
        bool marcarFalhaDefinitiva,
        CancellationToken cancellationToken)
    {
        Falhas.Add((mensagemId, novaContagemTentativas, atraso, erro, marcarFalhaDefinitiva));
        return Task.CompletedTask;
    }

    public Task<long> ContarPendentesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<long>(Pendentes.Count);
}

internal sealed class PublisherFake : IRabbitMqPublisher
{
    public List<PublicacaoAmqp> Publicacoes { get; } = [];
    public string? UltimaExchange { get; private set; }
    public string? UltimaRoutingKey { get; private set; }
    public Exception? ExcecaoALancar { get; set; }

    public Task PublicarEventoAsync(PublicacaoAmqp publicacao, CancellationToken cancellationToken) =>
        PublicarEmExchangeAsync(MessagingTopology.ExchangeEventos, publicacao.ChaveRoteamento, publicacao, cancellationToken);

    public Task PublicarEmExchangeAsync(
        string exchange,
        string routingKey,
        PublicacaoAmqp publicacao,
        CancellationToken cancellationToken)
    {
        if (ExcecaoALancar is not null)
        {
            return Task.FromException(ExcecaoALancar);
        }

        UltimaExchange = exchange;
        UltimaRoutingKey = routingKey;
        Publicacoes.Add(publicacao);
        return Task.CompletedTask;
    }
}

internal sealed class ScopeFactoryFake(BaixaEstoqueEventoProcessor processor) : IServiceScopeFactory
{
    public IServiceScope CreateScope() => new ScopeFake(processor);

    private sealed class ScopeFake(BaixaEstoqueEventoProcessor processor) : IServiceScope, IServiceProvider
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) =>
            serviceType == typeof(BaixaEstoqueEventoProcessor) ? processor : null;

        public void Dispose()
        {
        }
    }
}

internal sealed class EstoqueBaixaHandlerFake : IEstoqueBaixaEventoHandler
{
    public ResultadoProcessamentoBaixa Resultado { get; set; } =
        new(StatusProcessamentoBaixa.Processada);
    public TimeSpan Atraso { get; set; } = TimeSpan.Zero;
    public Exception? Excecao { get; set; }

    public async Task<ResultadoProcessamentoBaixa> ProcessarAsync(
        Guid mensagemId,
        BaixaEstoqueSolicitadaEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        if (Atraso > TimeSpan.Zero)
        {
            await Task.Delay(Atraso, cancellationToken);
        }

        if (Excecao is not null)
        {
            throw Excecao;
        }

        return Resultado;
    }
}
