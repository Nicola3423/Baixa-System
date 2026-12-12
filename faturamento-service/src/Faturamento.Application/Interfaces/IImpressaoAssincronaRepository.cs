using Faturamento.Domain.Common;

namespace Faturamento.Application.Interfaces;

public sealed record ImpressaoAssincronaReserva(
    Guid NotaId,
    long Numero,
    string Status,
    DateTimeOffset? FechadaEm,
    bool Reexecutado);

public interface IImpressaoAssincronaRepository
{
    Task<Resultado<ImpressaoAssincronaReserva>> SolicitarImpressaoAssincronaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        string chaveIdempotenciaDownstream,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken);

    Task<Resultado<bool>> ConcluirPorEventoAsync(
        Guid mensagemId,
        Guid operacaoId,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken);

    Task<Resultado<bool>> RegistrarRejeicaoPorEventoAsync(
        Guid mensagemId,
        Guid operacaoId,
        string codigoErro,
        string motivo,
        string correlationId,
        CancellationToken cancellationToken);

    Task<Resultado> EnfileirarReconciliacaoAsync(
        Guid notaFiscalId,
        string chaveIdempotenciaDownstream,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken);
}
