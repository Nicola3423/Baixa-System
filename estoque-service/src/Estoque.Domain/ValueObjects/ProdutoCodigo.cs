using Estoque.Domain.Common;

namespace Estoque.Domain.ValueObjects;

public sealed record ProdutoCodigo
{
    public const int TamanhoMaximo = 64;

    private ProdutoCodigo(string valor)
    {
        Valor = valor;
    }

    public string Valor { get; }

    public static Resultado<ProdutoCodigo> Criar(string? valor)
    {
        var normalizado = valor?.Trim();
        return string.IsNullOrWhiteSpace(normalizado) || normalizado.Length > TamanhoMaximo
            ? Resultado<ProdutoCodigo>.Falha(ErrosDominio.CodigoProdutoInvalido)
            : Resultado<ProdutoCodigo>.Sucesso(new ProdutoCodigo(normalizado));
    }

    public override string ToString() => Valor;
}
