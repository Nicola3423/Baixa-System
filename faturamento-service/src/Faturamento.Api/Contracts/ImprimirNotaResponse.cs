namespace Faturamento.Api.Contracts;

public sealed record ImprimirNotaResponse(
    Guid Id,
    long Numero,
    string Status,
    DateTimeOffset? FechadaAt);
