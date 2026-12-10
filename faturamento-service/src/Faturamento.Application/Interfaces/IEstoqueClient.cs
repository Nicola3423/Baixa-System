using Faturamento.Application.DTOs;
using Faturamento.Domain.Common;

namespace Faturamento.Application.Interfaces;

public interface IEstoqueClient
{
    Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken);

    Task<Resultado> BaixarAsync(
        BaixaEstoqueRequest requisicao,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken);
}
