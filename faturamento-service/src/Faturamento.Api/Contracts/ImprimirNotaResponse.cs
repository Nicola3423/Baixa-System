using System.Text.Json.Serialization;

namespace Faturamento.Api.Contracts;

public sealed record ImprimirNotaResponse(
    Guid Id,
    long Numero,
    string Status,
    [property: JsonPropertyName("fechadaAt")] DateTimeOffset? FechadaEm);

public sealed record ImprimirNotaAsyncResponse(
    Guid NotaId,
    Guid OperacaoId,
    long Numero,
    string Status,
    [property: JsonPropertyName("fechadaAt")] DateTimeOffset? FechadaEm,
    string CorrelationId);
