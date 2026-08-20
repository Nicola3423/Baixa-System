using System.ComponentModel.DataAnnotations;
using Estoque.Domain.ValueObjects;

namespace Estoque.Api.Contracts;

public sealed record CreateProdutoRequest
{
    [Required]
    [MaxLength(ProdutoCodigo.MaxLength)]
    public string? Codigo { get; init; }

    [Required]
    [MaxLength(ProdutoDescricao.MaxLength)]
    public string? Descricao { get; init; }

    [Range(0, int.MaxValue)]
    public int Saldo { get; init; }
}

public sealed record UpdateProdutoRequest
{
    [Required]
    [MaxLength(ProdutoCodigo.MaxLength)]
    public string? Codigo { get; init; }

    [Required]
    [MaxLength(ProdutoDescricao.MaxLength)]
    public string? Descricao { get; init; }

    [Range(1, long.MaxValue)]
    public long ExpectedVersion { get; init; }
}

public sealed record UpdateSaldoRequest
{
    [Range(1, int.MaxValue)]
    public int Quantidade { get; init; }

    [Range(1, long.MaxValue)]
    public long ExpectedVersion { get; init; }
}

