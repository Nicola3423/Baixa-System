using System.ComponentModel.DataAnnotations;

namespace Estoque.Api.Contracts;

public sealed record ResolverProdutosRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(100)]
    public IReadOnlyList<Guid>? ProdutoIds { get; init; }
}
