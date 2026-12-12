using Estoque.Application.DTOs;
using Estoque.Application.Services;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;

namespace Estoque.Application.UseCases;

public sealed class BaixaEstoqueUseCases
{
    public const int TamanhoMaximoChaveIdempotencia =
        BaixaEstoqueItemNormalizer.TamanhoMaximoChaveIdempotencia;

    private readonly IEstoqueBaixaRepository _repositorio;

    public BaixaEstoqueUseCases(IEstoqueBaixaRepository repositorio)
    {
        _repositorio = repositorio;
    }

    public async Task<Resultado<BaixaEstoqueDto>> ExecutarAsync(
        BaixaEstoqueCommand comando,
        CancellationToken cancellationToken)
    {
        var itensEntrada = comando.Itens?
            .Select(item => (item.ProdutoId, item.Quantidade))
            .ToArray();

        var normalizados = BaixaEstoqueItemNormalizer.Normalizar(
            comando.OperacaoId,
            comando.ChaveIdempotencia,
            itensEntrada);
        if (normalizados.EhFalha)
        {
            return Resultado<BaixaEstoqueDto>.Falha(normalizados.Erro);
        }

        var hashRequisicao = BaixaEstoqueItemNormalizer.CalcularHashRequisicao(
            comando.OperacaoId,
            normalizados.Valor!);

        var resultado = await _repositorio.BaixarEmLoteAsync(
            comando.OperacaoId,
            comando.ChaveIdempotencia!,
            hashRequisicao,
            normalizados.Valor!,
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Resultado<BaixaEstoqueDto>.Sucesso(Mapear(resultado.Valor!))
            : Resultado<BaixaEstoqueDto>.Falha(resultado.Erro);
    }

    private static BaixaEstoqueDto Mapear(BaixaEstoqueResultado resultado) => new(
        resultado.OperacaoId,
        resultado.Reexecutado,
        resultado.Itens
            .Select(item => new BaixaEstoqueItemDto(item.ProdutoId, item.Saldo, item.Versao))
            .ToArray());
}
