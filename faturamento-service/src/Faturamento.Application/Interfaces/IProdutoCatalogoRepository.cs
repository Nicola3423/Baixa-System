using Faturamento.Domain.Common;

namespace Faturamento.Application.Interfaces;

public sealed record ProdutoSnapshot(Guid Id, string Codigo, string Descricao);

/// <summary>
/// Projeção local (CQRS read model) do catálogo de produtos replicada via eventos RabbitMQ do estoque-service.
/// </summary>
public interface IProdutoCatalogoRepository
{
    Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverAtivosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        CancellationToken cancellationToken);

    Task<Resultado<bool>> AplicarEventoProdutoAsync(
        Guid mensagemId,
        Guid produtoId,
        string codigo,
        string descricao,
        long versao,
        bool ativo,
        string tipoEvento,
        string correlationId,
        CancellationToken cancellationToken);
}
