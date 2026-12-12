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

/// <summary>
/// Resultado da solicitação assíncrona de impressão via RabbitMQ e Transactional Outbox.
/// </summary>
public sealed record ImprimirNotaAsyncResultado(
    Guid NotaId,
    Guid OperacaoId,
    long Numero,
    string Status,
    DateTimeOffset? FechadaEm,
    string CorrelationId,
    bool Reexecutado);
