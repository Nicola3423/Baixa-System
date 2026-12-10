using Faturamento.Domain.Enums;

namespace Faturamento.Application.DTOs;

/// <summary>
/// Resultado da operação de impressão e fechamento de nota fiscal.
/// </summary>
public sealed record ImprimirNotaResultado(
    Guid Id,
    long Numero,
    StatusNF Status,
    DateTimeOffset? FechadaEm,
    bool Reexecutado);
