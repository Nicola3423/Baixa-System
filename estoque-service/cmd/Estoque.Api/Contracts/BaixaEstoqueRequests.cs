using System.ComponentModel.DataAnnotations;

namespace Estoque.Api.Contracts;

public sealed record BaixaEstoqueRequest
{
    public Guid OperacaoId { get; init; }

    [Required]
    [MinLength(1)]
    public IReadOnlyList<BaixaEstoqueItemRequest>? Itens { get; init; }
}

public sealed record BaixaEstoqueItemRequest
{
    public Guid ProdutoId { get; init; }

    [Range(1, int.MaxValue)]
    public int Quantidade { get; init; }
}
