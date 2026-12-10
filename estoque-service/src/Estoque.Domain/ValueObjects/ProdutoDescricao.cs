using Estoque.Domain.Common;

namespace Estoque.Domain.ValueObjects;

public sealed record ProdutoDescricao
{
    public const int TamanhoMaximo = 255;

    private ProdutoDescricao(string valor)
    {
        Valor = valor;
    }

    public string Valor { get; }

    public static Resultado<ProdutoDescricao> Criar(string? valor)
    {
        var normalizado = valor?.Trim();
        return string.IsNullOrWhiteSpace(normalizado) || normalizado.Length > TamanhoMaximo
            ? Resultado<ProdutoDescricao>.Falha(ErrosDominio.DescricaoProdutoInvalida)
            : Resultado<ProdutoDescricao>.Sucesso(new ProdutoDescricao(normalizado));
    }

    public override string ToString() => Valor;
}
