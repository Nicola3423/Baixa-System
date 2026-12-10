using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.ValueObjects;

namespace Estoque.Domain.Repositories;

public interface IProdutoRepository
{
    Task<Resultado<Produto>> CriarAsync(Produto produto, CancellationToken cancellationToken);

    Task<Resultado<Produto>> ObterPorIdAsync(Guid id, CancellationToken cancellationToken);

    Task<Resultado<IReadOnlyList<Produto>>> ResolverAtivosPorIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken);

    Task<Resultado<IReadOnlyList<Produto>>> ListarAtivosAsync(
        ProdutoCodigo? aposCodigo,
        int quantidade,
        CancellationToken cancellationToken);

    Task<Resultado<Produto>> AtualizarDetalhesAsync(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        long versaoEsperada,
        CancellationToken cancellationToken);

    Task<Resultado<Produto>> AtualizarSaldoAsync(
        Guid id,
        long versaoEsperada,
        int quantidade,
        CancellationToken cancellationToken);

    Task<Resultado> ExcluirLogicamenteAsync(
        Guid id,
        long versaoEsperada,
        CancellationToken cancellationToken);
}
