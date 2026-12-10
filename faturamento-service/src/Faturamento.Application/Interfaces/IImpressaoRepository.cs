using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;

namespace Faturamento.Application.Interfaces;

public sealed record ImpressaoReserva(NotaFiscal NotaFiscal, bool Reexecutado);

public interface IImpressaoRepository
{
    Task<Resultado<ImpressaoReserva>> TentarReservarAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken);

    Task<Resultado<NotaFiscal>> ConcluirAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken);

    Task<Resultado> RegistrarFalhaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        Erro motivo,
        CancellationToken cancellationToken);

    Task<Resultado> LiberarReservaParaRetentativaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken);
}
