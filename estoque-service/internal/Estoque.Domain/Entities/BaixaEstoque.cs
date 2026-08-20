namespace Estoque.Domain.Entities;

public sealed record BaixaEstoqueItem(Guid ProdutoId, int Quantidade);

public sealed record BaixaEstoqueItemResultado(Guid ProdutoId, int Saldo, long Version);

public sealed record BaixaEstoqueResultado(
    Guid OperacaoId,
    IReadOnlyList<BaixaEstoqueItemResultado> Itens,
    bool Replayed);
