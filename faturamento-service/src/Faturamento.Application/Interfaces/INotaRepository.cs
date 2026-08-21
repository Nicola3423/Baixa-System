using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;

namespace Faturamento.Application.Interfaces;

public interface INotaRepository
{
    Task<Result<NotaFiscal>> CreateAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<Result<NotaFiscal>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<NotaFiscal>>> ListAsync(
        long? beforeNumero,
        int take,
        CancellationToken cancellationToken);

    Task<Result<NotaFiscal>> ReplaceItemsAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<Result> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken);
}
