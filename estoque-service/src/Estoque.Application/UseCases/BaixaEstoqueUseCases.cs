using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Estoque.Application.DTOs;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;

namespace Estoque.Application.UseCases;

public sealed class BaixaEstoqueUseCases
{
    public const int TamanhoMaximoChaveIdempotencia = 255;

    private readonly IEstoqueBaixaRepository _repositorio;

    public BaixaEstoqueUseCases(IEstoqueBaixaRepository repositorio)
    {
        _repositorio = repositorio;
    }

    public async Task<Resultado<BaixaEstoqueDto>> ExecutarAsync(
        BaixaEstoqueCommand comando,
        CancellationToken cancellationToken)
    {
        if (comando.OperacaoId == Guid.Empty)
        {
            return Resultado<BaixaEstoqueDto>.Falha(ErrosDominio.IdOperacaoInvalido);
        }

        if (!ChaveIdempotenciaValida(comando.ChaveIdempotencia))
        {
            return Resultado<BaixaEstoqueDto>.Falha(ErrosDominio.ChaveIdempotenciaInvalida);
        }

        if (comando.Itens is null || comando.Itens.Count == 0)
        {
            return Resultado<BaixaEstoqueDto>.Falha(ErrosDominio.ItensBaixaVazios);
        }

        var quantidades = new Dictionary<Guid, long>();
        foreach (var item in comando.Itens)
        {
            if (item.ProdutoId == Guid.Empty)
            {
                return Resultado<BaixaEstoqueDto>.Falha(ErrosDominio.IdProdutoInvalido);
            }

            if (item.Quantidade <= 0)
            {
                return Resultado<BaixaEstoqueDto>.Falha(ErrosDominio.QuantidadeBaixaInvalida);
            }

            quantidades.TryGetValue(item.ProdutoId, out var acumulado);
            var total = acumulado + item.Quantidade;
            if (total > int.MaxValue)
            {
                return Resultado<BaixaEstoqueDto>.Falha(ErrosDominio.QuantidadeBaixaInvalida);
            }

            quantidades[item.ProdutoId] = total;
        }

        var itensNormalizados = quantidades
            .OrderBy(par => par.Key)
            .Select(par => new BaixaEstoqueItem(par.Key, checked((int)par.Value)))
            .ToArray();
        var hashRequisicao = CalcularHashRequisicao(comando.OperacaoId, itensNormalizados);

        var resultado = await _repositorio.BaixarEmLoteAsync(
            comando.OperacaoId,
            comando.ChaveIdempotencia!,
            hashRequisicao,
            itensNormalizados,
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Resultado<BaixaEstoqueDto>.Sucesso(Mapear(resultado.Valor!))
            : Resultado<BaixaEstoqueDto>.Falha(resultado.Erro);
    }

    private static bool ChaveIdempotenciaValida(string? valor) =>
        !string.IsNullOrWhiteSpace(valor) &&
        valor.Length <= TamanhoMaximoChaveIdempotencia &&
        !valor.Any(char.IsControl);

    private static string CalcularHashRequisicao(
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

    private static BaixaEstoqueDto Mapear(BaixaEstoqueResultado resultado) => new(
        resultado.OperacaoId,
        resultado.Reexecutado,
        resultado.Itens
            .Select(item => new BaixaEstoqueItemDto(item.ProdutoId, item.Saldo, item.Versao))
            .ToArray());
}
