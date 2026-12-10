using Estoque.Domain.Common;
using Estoque.Domain.Entities;

namespace Estoque.Domain.Repositories;

public interface IEstoqueBaixaRepository
{
    Task<Resultado<BaixaEstoqueResultado>> BaixarEmLoteAsync(
        Guid operacaoId,
        string chaveIdempotencia,
        string hashRequisicao,
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken);
}
