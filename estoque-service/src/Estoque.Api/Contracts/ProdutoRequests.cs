using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Estoque.Domain.ValueObjects;

namespace Estoque.Api.Contracts;

public sealed record CriarProdutoRequest
{
    [Required]
    [MaxLength(ProdutoCodigo.TamanhoMaximo)]
    public string? Codigo { get; init; }

    [Required]
    [MaxLength(ProdutoDescricao.TamanhoMaximo)]
    public string? Descricao { get; init; }

    [Range(0, int.MaxValue)]
    public int Saldo { get; init; }
}

public sealed record AtualizarProdutoRequest
{
    [Required]
    [MaxLength(ProdutoCodigo.TamanhoMaximo)]
    public string? Codigo { get; init; }

    [Required]
    [MaxLength(ProdutoDescricao.TamanhoMaximo)]
    public string? Descricao { get; init; }

    [Range(1, long.MaxValue)]
    [JsonPropertyName("expectedVersion")]
    public long VersaoEsperada { get; init; }
}

public sealed record AtualizarSaldoRequest
{
    [Range(1, int.MaxValue)]
    public int Quantidade { get; init; }

    [Range(1, long.MaxValue)]
    [JsonPropertyName("expectedVersion")]
    public long VersaoEsperada { get; init; }
}
