using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.ValueObjects;

namespace Estoque.Domain.Repositories;

public interface IProdutoRepository
{
    Task<Result<Produto>> CreateAsync(Produto produto, CancellationToken cancellationToken);

    Task<Result<Produto>> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<Produto>>> ResolveActiveByIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<Produto>>> ListActiveAsync(
        ProdutoCodigo? afterCodigo,
        int take,
        CancellationToken cancellationToken);

    Task<Result<Produto>> UpdateDetailsAsync(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        long expectedVersion,
        CancellationToken cancellationToken);

    Task<Result<Produto>> UpdateSaldoAsync(
        Guid id,
        long expectedVersion,
        int quantidade,
        CancellationToken cancellationToken);

    Task<Result> SoftDeleteAsync(
        Guid id,
        long expectedVersion,
        CancellationToken cancellationToken);
}
