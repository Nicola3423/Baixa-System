using Estoque.Domain.Common;
using Estoque.Domain.Entities;

namespace Estoque.Domain.Repositories;

public interface IEstoqueBaixaRepository
{
    Task<Result<BaixaEstoqueResultado>> DebitBatchAsync(
        Guid operacaoId,
        string idempotencyKey,
        string requestHash,
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken);
}
