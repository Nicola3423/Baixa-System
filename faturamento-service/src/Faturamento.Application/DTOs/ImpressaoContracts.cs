namespace Faturamento.Application.DTOs;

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

/// <summary>
/// Estado consolidado do processamento assíncrono de impressão de uma nota fiscal.
/// </summary>
public sealed record StatusImpressaoNotaDto(
    Guid NotaId,
    long Numero,
    string StatusNota,
    string StatusImpressao,
    DateTimeOffset? FechadaEm,
    string? ErroCodigo,
    string? ErroMensagem);
