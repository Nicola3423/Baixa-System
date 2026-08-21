using Faturamento.Application.DTOs;
using Faturamento.Domain.Common;

namespace Faturamento.Application.Interfaces;

public interface IEstoqueClient
{
    Task<Result<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken);

    Task<Result> BaixarAsync(
        BaixaEstoqueRequest request,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken);
}
