using System.Text.Json.Serialization;

namespace Estoque.Domain.Entities;

public sealed record BaixaEstoqueItem(Guid ProdutoId, int Quantidade);

public sealed record BaixaEstoqueItemResultado(
    Guid ProdutoId,
    int Saldo,
    [property: JsonPropertyName("version")] long Versao);

public sealed record BaixaEstoqueResultado(
    Guid OperacaoId,
    IReadOnlyList<BaixaEstoqueItemResultado> Itens,
    bool Reexecutado);
