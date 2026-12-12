using System.Text.Json;
using Estoque.Infrastructure.Messaging;
using Estoque.Infrastructure.Persistence;

namespace Estoque.Infrastructure.Repositories;

internal static class ProdutoOutboxFactory
{
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    public static OutboxMensagemEstoqueRegistro CriarEventoProduto(
        ProdutoRegistro registro,
        string routingKey,
        string acao,
        DateTimeOffset agora)
    {
        var (traceParent, traceState, correlationId) = MessagingTelemetry.CapturarContextoAtual();
        var evento = new ProdutoDominioEvento(
            registro.Id,
            registro.Codigo,
            registro.Descricao,
            registro.Saldo,
            registro.Versao,
            acao,
            correlationId,
            agora);

        return new OutboxMensagemEstoqueRegistro
        {
            Id = Guid.NewGuid(),
            TipoEvento = routingKey,
            ChaveRoteamento = routingKey,
            AgregadoId = registro.Id,
            Payload = JsonSerializer.Serialize(evento, OpcoesJson),
            CorrelationId = correlationId,
            TraceParent = traceParent,
            TraceState = traceState,
            Status = "PENDING",
            Tentativas = 0,
            ProximaTentativaEm = agora,
            CriadoEm = agora,
        };
    }
}
