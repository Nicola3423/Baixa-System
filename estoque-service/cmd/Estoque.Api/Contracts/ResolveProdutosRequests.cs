using System.ComponentModel.DataAnnotations;

namespace Estoque.Api.Contracts;

public sealed record ResolveProdutosRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(100)]
    public IReadOnlyList<Guid>? ProdutoIds { get; init; }
}
