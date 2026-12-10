using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;

namespace Estoque.Application.Tests;

public sealed class BaixaEstoqueUseCasesTests
{
    [Fact]
    public async Task Executar_AgregaDuplicadosEOrdenaProdutosAntesDeChamarRepositorio()
    {
        var primeiroId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var segundoId = Guid.Parse("20000000-0000-0000-0000-000000000002");
        var repositorio = new RepositorioBaixaFalso();
        var casosUso = new BaixaEstoqueUseCases(repositorio);

        var resultado = await casosUso.ExecutarAsync(
            new BaixaEstoqueCommand(
                Guid.NewGuid(),
                "nf-impressao:123",
                [
                    new BaixaEstoqueItemCommand(segundoId, 2),
                    new BaixaEstoqueItemCommand(primeiroId, 1),
                    new BaixaEstoqueItemCommand(segundoId, 3),
                ]),
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.Equal(
            [new BaixaEstoqueItem(primeiroId, 1), new BaixaEstoqueItem(segundoId, 5)],
            repositorio.UltimosItens);
        Assert.Matches("^[0-9a-f]{64}$", repositorio.UltimoHashRequisicao);
    }

    [Fact]
    public async Task Executar_HashCanonicoIndependeDaOrdemEDuplicidadeDosItens()
    {
        var operacaoId = Guid.NewGuid();
        var primeiroId = Guid.NewGuid();
        var segundoId = Guid.NewGuid();
        var repositorio = new RepositorioBaixaFalso();
        var casosUso = new BaixaEstoqueUseCases(repositorio);

        await casosUso.ExecutarAsync(
            new BaixaEstoqueCommand(
                operacaoId,
                "same-key",
                [
                    new BaixaEstoqueItemCommand(primeiroId, 1),
                    new BaixaEstoqueItemCommand(segundoId, 2),
                    new BaixaEstoqueItemCommand(primeiroId, 3),
                ]),
            CancellationToken.None);
        var primeiroHash = repositorio.UltimoHashRequisicao;

        await casosUso.ExecutarAsync(
            new BaixaEstoqueCommand(
                operacaoId,
                "same-key",
                [
                    new BaixaEstoqueItemCommand(primeiroId, 4),
                    new BaixaEstoqueItemCommand(segundoId, 2),
                ]),
            CancellationToken.None);

        Assert.Equal(primeiroHash, repositorio.UltimoHashRequisicao);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Executar_RejeitaChaveIdempotenciaAusente(string? chave)
    {
        var repositorio = new RepositorioBaixaFalso();
        var casosUso = new BaixaEstoqueUseCases(repositorio);

        var resultado = await casosUso.ExecutarAsync(
            new BaixaEstoqueCommand(
                Guid.NewGuid(),
                chave,
                [new BaixaEstoqueItemCommand(Guid.NewGuid(), 1)]),
            CancellationToken.None);

        Assert.Equal(ErrosDominio.ChaveIdempotenciaInvalida, resultado.Erro);
        Assert.Equal(0, repositorio.Chamadas);
    }

    [Fact]
    public async Task Executar_RejeitaEstouroDeQuantidadeAposAgregacao()
    {
        var produtoId = Guid.NewGuid();
        var repositorio = new RepositorioBaixaFalso();
        var casosUso = new BaixaEstoqueUseCases(repositorio);

        var resultado = await casosUso.ExecutarAsync(
            new BaixaEstoqueCommand(
                Guid.NewGuid(),
                "key",
                [
                    new BaixaEstoqueItemCommand(produtoId, int.MaxValue),
                    new BaixaEstoqueItemCommand(produtoId, 1),
                ]),
            CancellationToken.None);

        Assert.Equal(ErrosDominio.QuantidadeBaixaInvalida, resultado.Erro);
        Assert.Equal(0, repositorio.Chamadas);
    }

    private sealed class RepositorioBaixaFalso : IEstoqueBaixaRepository
    {
        public int Chamadas { get; private set; }
        public string? UltimoHashRequisicao { get; private set; }
        public IReadOnlyList<BaixaEstoqueItem>? UltimosItens { get; private set; }

        public Task<Resultado<BaixaEstoqueResultado>> BaixarEmLoteAsync(
            Guid operacaoId,
            string chaveIdempotencia,
            string hashRequisicao,
            IReadOnlyList<BaixaEstoqueItem> itens,
            CancellationToken cancellationToken)
        {
            Chamadas++;
            UltimoHashRequisicao = hashRequisicao;
            UltimosItens = itens;
            var comprovante = new BaixaEstoqueResultado(
                operacaoId,
                itens.Select(item => new BaixaEstoqueItemResultado(
                    item.ProdutoId,
                    10 - item.Quantidade,
                    2)).ToArray(),
                Reexecutado: false);
            return Task.FromResult(Resultado<BaixaEstoqueResultado>.Sucesso(comprovante));
        }
    }
}
