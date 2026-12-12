using System.Text.Json.Serialization;

namespace Faturamento.Api.Contracts;

public sealed record ImprimirNotaAsyncResponse(
    Guid NotaId,
    Guid OperacaoId,
    long Numero,
    string Status,
    [property: JsonPropertyName("fechadaAt")] DateTimeOffset? FechadaEm,
    string CorrelationId);

public sealed record StatusImpressaoNotaResponse(
    Guid NotaId,
    long Numero,
    string StatusNota,
    string StatusImpressao,
    [property: JsonPropertyName("fechadaAt")] DateTimeOffset? FechadaEm,
    string? ErroCodigo,
    string? ErroMensagem);
