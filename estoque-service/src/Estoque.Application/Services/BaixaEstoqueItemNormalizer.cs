using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;

namespace Estoque.Application.Services;

public static class BaixaEstoqueItemNormalizer
{
    public const int TamanhoMaximoChaveIdempotencia = 255;

    public static bool ChaveIdempotenciaValida(string? valor) =>
        !string.IsNullOrWhiteSpace(valor) &&
        valor.Trim().Length <= TamanhoMaximoChaveIdempotencia &&
        !valor.Any(char.IsControl);

    public static Resultado<IReadOnlyList<BaixaEstoqueItem>> Normalizar(
        Guid operacaoId,
        string? chaveIdempotencia,
        IReadOnlyList<(Guid ProdutoId, int Quantidade)>? itens)
    {
        if (operacaoId == Guid.Empty)
        {
            return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(ErrosDominio.IdOperacaoInvalido);
        }

        if (!ChaveIdempotenciaValida(chaveIdempotencia))
        {
            return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(
                ErrosDominio.ChaveIdempotenciaInvalida);
        }

        if (itens is null || itens.Count == 0)
        {
            return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(ErrosDominio.ItensBaixaVazios);
        }

        var quantidades = new Dictionary<Guid, long>();
        foreach (var (produtoId, quantidade) in itens)
        {
            if (produtoId == Guid.Empty)
            {
                return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(ErrosDominio.IdProdutoInvalido);
            }

            if (quantidade <= 0)
            {
                return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(
                    ErrosDominio.QuantidadeBaixaInvalida);
            }

            quantidades.TryGetValue(produtoId, out var acumulado);
            var total = acumulado + quantidade;
            if (total > int.MaxValue)
            {
                return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(
                    ErrosDominio.QuantidadeBaixaInvalida);
            }

            quantidades[produtoId] = total;
        }

        var normalizados = quantidades
            .OrderBy(par => par.Key)
            .Select(par => new BaixaEstoqueItem(par.Key, checked((int)par.Value)))
            .ToArray();

        return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Sucesso(normalizados);
    }

    public static string CalcularHashRequisicao(
        Guid operacaoId,
        IReadOnlyList<BaixaEstoqueItem> itens)
    {
        var canonico = new StringBuilder("estoque-baixa:v1\n")
            .Append(operacaoId.ToString("D"))
            .Append('\n');

        foreach (var item in itens)
        {
            canonico.Append(item.ProdutoId.ToString("D"))
                .Append(':')
                .Append(item.Quantidade.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
        }

        var resumo = SHA256.HashData(Encoding.UTF8.GetBytes(canonico.ToString()));
        return Convert.ToHexString(resumo).ToLowerInvariant();
    }
}
