namespace Faturamento.Infrastructure.Messaging;

public sealed record OutboxMensagemPendente(
    Guid Id,
    string TipoEvento,
    string ChaveRoteamento,
    Guid AgregadoId,
    string Payload,
    string CorrelationId,
    string? TraceParent,
    string? TraceState,
    int Tentativas,
    DateTimeOffset CriadoEm);

public sealed record PublicacaoAmqp(
    Guid MensagemId,
    string TipoEvento,
    string ChaveRoteamento,
    string Payload,
    string CorrelationId,
    string? TraceParent,
    string? TraceState,
    IDictionary<string, object?>? CabecalhosExtras = null);

public sealed record MensagemEntregue(
    string MensagemId,
    string TipoEvento,
    string ChaveRoteamento,
    string CorpoJson,
    IDictionary<string, object?> Cabecalhos);

public enum AcaoConsumo
{
    Confirmar = 1,
    Duplicada = 2,
    Retentar = 3,
    EnviarDlq = 4,
}

public sealed record DecisaoConsumo(
    AcaoConsumo Acao,
    string? FilaDestino = null,
    int ProximaTentativa = 0,
    string? Motivo = null);

public enum StatusProcessamentoResultado
{
    Processada = 1,
    Duplicada = 2,
    FalhaTransitoria = 3,
}

public sealed record ResultadoProcessamentoEvento(
    StatusProcessamentoResultado Status,
    string? Motivo = null);
