using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;

namespace Estoque.Application.Tests;

public sealed class ProdutoUseCasesTests
{
    private static readonly DateTimeOffset Agora = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Criar_NaoChamaRepositorioQuandoEntradaEhInvalida()
    {
        var repositorio = new RepositorioProdutoFalso();
        var casosUso = CriarCasosUso(repositorio);

        var resultado = await casosUso.CriarAsync(
            new CriarProdutoCommand("", "Produto", 0),
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.CodigoProdutoInvalido, resultado.Erro);
        Assert.Equal(0, repositorio.ChamadasCriar);
    }

    [Fact]
    public async Task AtualizarSaldo_EncaminhaVersaoEsperadaEQuantidade()
    {
        var produto = CriarProduto("SKU", saldo: 7, versao: 4);
        var repositorio = new RepositorioProdutoFalso
        {
            ResultadoAtualizarSaldo = Resultado<Produto>.Sucesso(produto),
        };
        var casosUso = CriarCasosUso(repositorio);

        var resultado = await casosUso.AtualizarSaldoAsync(
            new AtualizarSaldoCommand(produto.Id, 3, 4),
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.Equal((produto.Id, 4L, 3), repositorio.UltimaAtualizacaoSaldo);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    public async Task AtualizarSaldo_RejeitaQuantidadeOuVersaoInvalidas(int quantidade, long versao)
    {
        var repositorio = new RepositorioProdutoFalso();
        var casosUso = CriarCasosUso(repositorio);

        var resultado = await casosUso.AtualizarSaldoAsync(
            new AtualizarSaldoCommand(Guid.NewGuid(), quantidade, versao),
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Null(repositorio.UltimaAtualizacaoSaldo);
    }

    [Fact]
    public async Task Listar_UsaCursorOpacoERetornaTokenDaProximaPagina()
    {
        var primeiro = CriarProduto("A", 1, 1);
        var segundo = CriarProduto("B", 1, 1);
        var extra = CriarProduto("C", 1, 1);
        var repositorio = new RepositorioProdutoFalso
        {
            Produtos = [primeiro, segundo, extra],
        };
        var casosUso = CriarCasosUso(repositorio);

        var resultado = await casosUso.ListarAsync(
            new ListarProdutosQuery(null, 2),
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.Equal(2, resultado.Valor!.Itens.Count);
        Assert.True(resultado.Valor.PossuiMais);
        Assert.False(string.IsNullOrWhiteSpace(resultado.Valor.ProximoCursor));

        var decodificado = CursorCodec.Decodificar(resultado.Valor.ProximoCursor);
        Assert.True(decodificado.EhSucesso);
        Assert.Equal("B", decodificado.Valor!.Valor);
        Assert.Equal(3, repositorio.UltimoLimiteSolicitado);
    }

    [Fact]
    public async Task Listar_RejeitaCursorAdulteradoAntesDeChamarRepositorio()
    {
        var repositorio = new RepositorioProdutoFalso();
        var casosUso = CriarCasosUso(repositorio);

        var resultado = await casosUso.ListarAsync(
            new ListarProdutosQuery("not-a-valid-cursor", 20),
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.CursorInvalido, resultado.Erro);
        Assert.Equal(0, repositorio.ChamadasListar);
    }

    [Fact]
    public async Task ResolverAtivos_PreservaOrdemSolicitadaERetornaSomenteMetadados()
    {
        var primeiro = CriarProduto("SKU-B", 7, 3);
        var segundo = CriarProduto("SKU-A", 2, 8);
        var repositorio = new RepositorioProdutoFalso
        {
            ResultadoResolucao = Resultado<IReadOnlyList<Produto>>.Sucesso([primeiro, segundo]),
        };
        var casosUso = CriarCasosUso(repositorio);

        var resultado = await casosUso.ResolverAtivosAsync(
            new ResolverProdutosCommand([primeiro.Id, segundo.Id]),
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.Equal([primeiro.Id, segundo.Id], resultado.Valor!.Itens.Select(item => item.Id));
        Assert.Equal(["SKU-B", "SKU-A"], resultado.Valor.Itens.Select(item => item.Codigo));
        Assert.Equal([primeiro.Id, segundo.Id], repositorio.UltimosIdsResolvidos);
    }

    [Fact]
    public async Task ResolverAtivos_RejeitaIdsDuplicadosAntesDeChamarRepositorio()
    {
        var repositorio = new RepositorioProdutoFalso();
        var casosUso = CriarCasosUso(repositorio);
        var id = Guid.NewGuid();

        var resultado = await casosUso.ResolverAtivosAsync(
            new ResolverProdutosCommand([id, id]),
            CancellationToken.None);

        Assert.Equal(ErrosDominio.ProdutoDuplicadoNaConsulta, resultado.Erro);
        Assert.Null(repositorio.UltimosIdsResolvidos);
    }

    [Fact]
    public void Cursor_PreservaCodigoUnicodeNoTamanhoMaximo()
    {
        var codigo = ProdutoCodigo.Criar(new string('\u754C', ProdutoCodigo.TamanhoMaximo));

        var codificado = CursorCodec.Codificar(codigo.Valor!);
        var decodificado = CursorCodec.Decodificar(codificado);

        Assert.True(decodificado.EhSucesso);
        Assert.Equal(codigo.Valor, decodificado.Valor);
    }

    [Fact]
    public void Cursor_RejeitaUtf8InvalidoEmVezDeSubstituirBytes()
    {
        var decodificado = CursorCodec.Decodificar("djE6_w");

        Assert.True(decodificado.EhFalha);
        Assert.Equal(ErrosDominio.CursorInvalido, decodificado.Erro);
    }

    private static ProdutoUseCases CriarCasosUso(RepositorioProdutoFalso repositorio) =>
        new(repositorio, new ProvedorTempoFixo(Agora));

    private static Produto CriarProduto(string codigo, int saldo, long versao) =>
        Produto.Restaurar(Guid.NewGuid(), codigo, "Produto", saldo, versao, Agora, Agora, null).Valor!;

    private sealed class ProvedorTempoFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }

    private sealed class RepositorioProdutoFalso : IProdutoRepository
    {
        public int ChamadasCriar { get; private set; }
        public int ChamadasListar { get; private set; }
        public int UltimoLimiteSolicitado { get; private set; }
        public (Guid Id, long Versao, int Quantidade)? UltimaAtualizacaoSaldo { get; private set; }
        public IReadOnlyList<Produto> Produtos { get; init; } = [];
        public Resultado<Produto>? ResultadoAtualizarSaldo { get; init; }
        public Resultado<IReadOnlyList<Produto>> ResultadoResolucao { get; init; } =
            Resultado<IReadOnlyList<Produto>>.Sucesso([]);
        public IReadOnlyCollection<Guid>? UltimosIdsResolvidos { get; private set; }

        public Task<Resultado<Produto>> CriarAsync(Produto produto, CancellationToken cancellationToken)
        {
            ChamadasCriar++;
            return Task.FromResult(Resultado<Produto>.Sucesso(produto));
        }

        public Task<Resultado<Produto>> ObterPorIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado));

        public Task<Resultado<IReadOnlyList<Produto>>> ResolverAtivosPorIdsAsync(
            IReadOnlyCollection<Guid> ids,
            CancellationToken cancellationToken)
        {
            UltimosIdsResolvidos = ids.ToArray();
            return Task.FromResult(ResultadoResolucao);
        }

        public Task<Resultado<IReadOnlyList<Produto>>> ListarAtivosAsync(
            ProdutoCodigo? aposCodigo,
            int quantidade,
            CancellationToken cancellationToken)
        {
            ChamadasListar++;
            UltimoLimiteSolicitado = quantidade;
            return Task.FromResult(Resultado<IReadOnlyList<Produto>>.Sucesso(Produtos));
        }

        public Task<Resultado<Produto>> AtualizarDetalhesAsync(
            Guid id,
            ProdutoCodigo codigo,
            ProdutoDescricao descricao,
            long versaoEsperada,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado));

        public Task<Resultado<Produto>> AtualizarSaldoAsync(
            Guid id,
            long versaoEsperada,
            int quantidade,
            CancellationToken cancellationToken)
        {
            UltimaAtualizacaoSaldo = (id, versaoEsperada, quantidade);
            return Task.FromResult(
                ResultadoAtualizarSaldo ?? Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado));
        }

        public Task<Resultado> ExcluirLogicamenteAsync(
            Guid id,
            long versaoEsperada,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado.Falha(ErrosDominio.ProdutoNaoEncontrado));
    }
}
