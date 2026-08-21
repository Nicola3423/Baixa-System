using Faturamento.Domain.Enums;

namespace Faturamento.Application.DTOs;

/// <summary>
/// Resultado da operação de impressão e fechamento de nota fiscal.
/// </summary>
public sealed record ImprimirNotaResult(
    Guid Id,
    long Numero,
    StatusNF Status,
    DateTimeOffset? FechadaAt,
    bool Replayed);
