using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;

namespace Faturamento.Application.Interfaces;

public sealed record ImpressaoClaim(NotaFiscal NotaFiscal, bool Replayed);

public interface IImpressaoRepository
{
    Task<Result<ImpressaoClaim>> TryClaimAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken);

    Task<Result<NotaFiscal>> CompleteAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken);

    Task<Result> FailAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        Error reason,
        CancellationToken cancellationToken);

    Task<Result> MakeClaimRetryableAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken);
}
