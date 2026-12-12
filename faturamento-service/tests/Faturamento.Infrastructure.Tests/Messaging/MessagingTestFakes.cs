using System.Text.Json;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Faturamento.Infrastructure.Tests.Messaging;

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
        MessagingTopology.RkBaixaSolicitada,
        MessagingTopology.RkBaixaSolicitada,
        Guid.NewGuid(),
        "{}",
        "corr-outbox",
        null,
        null,
        tentativas,
        DateTimeOffset.UtcNow);

    public static MensagemEntregue CriarEntrega(
        string mensagemId,
        string tipoEvento,
        string corpo,
        int retryCount = 0) => new(
            mensagemId,
            tipoEvento,
            tipoEvento,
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
    public string? UltimaExchange { get; private set; }
    public string? UltimaRoutingKey { get; private set; }
    public Exception? Excecao { get; set; }

    public Task PublicarEventoAsync(PublicacaoAmqp publicacao, CancellationToken cancellationToken) =>
        PublicarEmExchangeAsync(MessagingTopology.ExchangeEventos, publicacao.ChaveRoteamento, publicacao, cancellationToken);

    public Task PublicarEmExchangeAsync(
        string exchange,
        string routingKey,
        PublicacaoAmqp publicacao,
        CancellationToken cancellationToken)
    {
        if (Excecao is not null)
        {
            return Task.FromException(Excecao);
        }

        UltimaExchange = exchange;
        UltimaRoutingKey = routingKey;
        return Task.CompletedTask;
    }
}

internal sealed class ScopeFactoryFake(object servico) : IServiceScopeFactory
{
    public IServiceScope CreateScope() => new ScopeFake(servico);

    private sealed class ScopeFake(object servico) : IServiceScope, IServiceProvider
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) =>
            serviceType.IsInstanceOfType(servico) ? servico : null;

        public void Dispose()
        {
        }
    }
}

internal sealed class ResultadoHandlerFake : IResultadoBaixaEventoHandler
{
    public ResultadoProcessamentoEvento Resultado { get; set; } =
        new(StatusProcessamentoResultado.Processada);
    public TimeSpan Atraso { get; set; } = TimeSpan.Zero;

    public async Task<ResultadoProcessamentoEvento> ProcessarConfirmacaoAsync(
        Guid mensagemId,
        BaixaEstoqueConfirmadaEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        if (Atraso > TimeSpan.Zero)
        {
            await Task.Delay(Atraso, cancellationToken);
        }

        return Resultado;
    }

    public async Task<ResultadoProcessamentoEvento> ProcessarRejeicaoAsync(
        Guid mensagemId,
        BaixaEstoqueRejeitadaEvento evento,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (Atraso > TimeSpan.Zero)
        {
            await Task.Delay(Atraso, cancellationToken);
        }

        return Resultado;
    }
}

internal sealed class ProdutoCatalogoHandlerFake : IProdutoCatalogoEventoHandler
{
    public ResultadoProcessamentoEvento Resultado { get; set; } =
        new(StatusProcessamentoResultado.Processada);
    public TimeSpan Atraso { get; set; } = TimeSpan.Zero;
    public Exception? Excecao { get; set; }

    public async Task<ResultadoProcessamentoEvento> ProcessarAsync(
        Guid mensagemId,
        string tipoEvento,
        ProdutoDominioEvento evento,
        string correlationId,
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

internal sealed class RepositorioAssincronoStub : IImpressaoAssincronaRepository
{
    public Resultado<bool> Resultado { get; set; } = Resultado<bool>.Sucesso(true);

    public Task<Resultado<ImpressaoAssincronaReserva>> SolicitarImpressaoAssincronaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        string chaveIdempotenciaDownstream,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado<ImpressaoAssincronaReserva>.Sucesso(
            new ImpressaoAssincronaReserva(notaFiscalId, 1, "PROCESSANDO", null, false)));

    public Task<Resultado<StatusImpressaoNotaDto>> ObterStatusImpressaoAsync(
        Guid notaFiscalId,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado<StatusImpressaoNotaDto>.Sucesso(
            new StatusImpressaoNotaDto(notaFiscalId, 1, "ABERTA", "PROCESSANDO", null, null, null)));

    public Task<Resultado<bool>> ConcluirPorEventoAsync(
        Guid mensagemId,
        Guid operacaoId,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado);

    public Task<Resultado<bool>> RegistrarRejeicaoPorEventoAsync(
        Guid mensagemId,
        Guid operacaoId,
        string codigoErro,
        string motivo,
        string correlationId,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado);
}

internal sealed class ProdutoCatalogoRepositoryStub : IProdutoCatalogoRepository
{
    public Resultado<bool> ResultadoAplicacao { get; set; } = Resultado<bool>.Sucesso(true);
    public bool? UltimoAtivo { get; private set; }
    public string? UltimoCodigo { get; private set; }

    public Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverAtivosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso([]));

    public Task<Resultado<bool>> AplicarEventoProdutoAsync(
        Guid mensagemId,
        Guid produtoId,
        string codigo,
        string descricao,
        long versao,
        bool ativo,
        string tipoEvento,
        string correlationId,
        CancellationToken cancellationToken)
    {
        UltimoAtivo = ativo;
        UltimoCodigo = codigo;
        return Task.FromResult(ResultadoAplicacao);
    }
}
