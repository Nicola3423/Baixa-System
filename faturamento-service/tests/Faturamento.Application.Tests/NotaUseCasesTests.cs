using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.Tests;

public sealed class NotaUseCasesTests
{
    private static readonly DateTimeOffset Agora =
        new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Criar_PersisteSnapshotAutoritativoDoEstoqueEPropagaMetadados()
    {
        var produtoId = Guid.NewGuid();
        var repositorio = new RepositorioNotaFake();
        var estoque = new EstoqueClientFake
        {
            ResultadoResolucao = Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso(
                [new ProdutoSnapshot(produtoId, " SKU-AUTH ", " Produto autoritativo ")]),
        };
        var casosUso = CriarCasosUso(repositorio, estoque);

        var resultado = await casosUso.CriarAsync(
            new CriarNotaCommand([new NotaItemCommand(produtoId, 2)]),
            "corr-create:123",
            "Bearer jwt-token",
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        var item = Assert.Single(repositorio.UltimosItens!);
        Assert.Equal("SKU-AUTH", item.ProdutoCodigo);
        Assert.Equal("Produto autoritativo", item.ProdutoDescricao);
        Assert.Equal("ABERTA", resultado.Valor!.Status);
        Assert.Equal([produtoId], estoque.UltimosIdsResolvidos);
        Assert.Equal("corr-create:123", estoque.UltimoCorrelationId);
        Assert.Equal("Bearer jwt-token", estoque.UltimaAutorizacao);
        Assert.Equal(1, repositorio.ChamadasCriar);
    }

    [Fact]
    public async Task Criar_RejeitaProdutosDuplicadosAntesDeChamarEstoqueOuRepositorio()
    {
        var repositorio = new RepositorioNotaFake();
        var estoque = new EstoqueClientFake();
        var casosUso = CriarCasosUso(repositorio, estoque);
        var produtoId = Guid.NewGuid();

        var resultado = await casosUso.CriarAsync(
            new CriarNotaCommand(
            [
                new NotaItemCommand(produtoId, 1),
                new NotaItemCommand(produtoId, 2),
            ]),
            "corr-duplicate",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.ProdutoDuplicadoNaNota, resultado.Erro);
        Assert.Equal(0, estoque.ChamadasResolver);
        Assert.Equal(0, repositorio.ChamadasCriar);
    }

    [Fact]
    public async Task Criar_RejeitaExcessoDeItensAntesDeChamarEstoqueOuRepositorio()
    {
        var repositorio = new RepositorioNotaFake();
        var estoque = new EstoqueClientFake();
        var casosUso = CriarCasosUso(repositorio, estoque);
        var itens = Enumerable.Range(0, NotaUseCases.MaximoItens + 1)
            .Select(_ => new NotaItemCommand(Guid.NewGuid(), 1))
            .ToArray();

        var resultado = await casosUso.CriarAsync(
            new CriarNotaCommand(itens),
            "corr-too-many-items",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.LimiteItensNotaExcedido, resultado.Erro);
        Assert.Equal(0, estoque.ChamadasResolver);
        Assert.Equal(0, repositorio.ChamadasCriar);
    }

    [Fact]
    public async Task Criar_NaoPersisteQuandoResolucaoNoEstoqueFalha()
    {
        var repositorio = new RepositorioNotaFake();
        var estoque = new EstoqueClientFake
        {
            ResultadoResolucao = Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(
                ErrosDominio.EstoqueIndisponivel),
        };
        var casosUso = CriarCasosUso(repositorio, estoque);

        var resultado = await casosUso.CriarAsync(
            new CriarNotaCommand([new NotaItemCommand(Guid.NewGuid(), 1)]),
            "corr-stock-failure",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.EstoqueIndisponivel, resultado.Erro);
        Assert.Equal(1, estoque.ChamadasResolver);
        Assert.Equal(0, repositorio.ChamadasCriar);
    }

    [Fact]
    public async Task Atualizar_ResolveSnapshotAntesDeSubstituirItens()
    {
        var notaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var repositorio = new RepositorioNotaFake();
        var estoque = new EstoqueClientFake
        {
            ResultadoResolucao = Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso(
                [new ProdutoSnapshot(produtoId, "SKU-UPDATED", "Produto atualizado")]),
        };
        var casosUso = CriarCasosUso(repositorio, estoque);

        var resultado = await casosUso.AtualizarAsync(
            new AtualizarNotaCommand(notaId, [new NotaItemCommand(produtoId, 4)]),
            "corr-update",
            "Bearer update-token",
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        var item = Assert.Single(repositorio.UltimosItens!);
        Assert.Equal("SKU-UPDATED", item.ProdutoCodigo);
        Assert.Equal("Produto atualizado", item.ProdutoDescricao);
        Assert.Equal(4, item.Quantidade);
        Assert.Equal(1, repositorio.ChamadasSubstituir);
        Assert.Equal("corr-update", estoque.UltimoCorrelationId);
        Assert.Equal("Bearer update-token", estoque.UltimaAutorizacao);
    }

    [Fact]
    public async Task Listar_UsaPaginacaoKeysetDecrescenteERetornaProximoCursorOpaco()
    {
        var repositorio = new RepositorioNotaFake
        {
            ResultadoListagem = Resultado<IReadOnlyList<NotaFiscal>>.Sucesso(
            [
                CriarNota(30),
                CriarNota(29),
                CriarNota(28),
            ]),
        };
        var casosUso = CriarCasosUso(repositorio, new EstoqueClientFake());

        var resultado = await casosUso.ListarAsync(
            new ListarNotasQuery(NotaCursorCodec.Codificar(50), 2),
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.Equal(50, repositorio.UltimoAntesDoNumero);
        Assert.Equal(3, repositorio.UltimaQuantidade);
        Assert.Equal([30L, 29L], resultado.Valor!.Itens.Select(item => item.Numero));
        Assert.True(resultado.Valor.TemMais);
        Assert.Equal(29, NotaCursorCodec.Decodificar(resultado.Valor.ProximoCursor).Valor);
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("eHh4")]
    public async Task Listar_RejeitaCursorMalformado(string cursor)
    {
        var repositorio = new RepositorioNotaFake();
        var casosUso = CriarCasosUso(repositorio, new EstoqueClientFake());

        var resultado = await casosUso.ListarAsync(
            new ListarNotasQuery(cursor, 20),
            CancellationToken.None);

        Assert.Equal(ErrosDominio.CursorInvalido, resultado.Erro);
        Assert.Null(repositorio.UltimaQuantidade);
    }

    private static NotaUseCases CriarCasosUso(
        RepositorioNotaFake repositorio,
        EstoqueClientFake estoque) =>
        new(repositorio, estoque, new ProvedorTempoFixo(Agora));

    private static NotaFiscal CriarNota(long numero)
    {
        var id = Guid.NewGuid();
        var item = ItemNota.Restaurar(
            Guid.NewGuid(),
            id,
            Guid.NewGuid(),
            $"SKU-{numero}",
            "Produto",
            1,
            Agora).Valor!;
        return NotaFiscal.Restaurar(
            id,
            numero,
            StatusNF.Aberta,
            [item],
            Agora,
            Agora,
            null).Valor!;
    }

    private sealed class ProvedorTempoFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }

    private sealed class EstoqueClientFake : IEstoqueClient
    {
        public int ChamadasResolver { get; private set; }
        public IReadOnlyCollection<Guid>? UltimosIdsResolvidos { get; private set; }
        public string? UltimoCorrelationId { get; private set; }
        public string? UltimaAutorizacao { get; private set; }
        public Resultado<IReadOnlyList<ProdutoSnapshot>> ResultadoResolucao { get; init; } =
            Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso([]);

        public Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
            IReadOnlyCollection<Guid> produtoIds,
            string correlationId,
            string? autorizacao,
            CancellationToken cancellationToken)
        {
            ChamadasResolver++;
            UltimosIdsResolvidos = produtoIds.ToArray();
            UltimoCorrelationId = correlationId;
            UltimaAutorizacao = autorizacao;
            return Task.FromResult(ResultadoResolucao);
        }

        public Task<Resultado> BaixarAsync(
            BaixaEstoqueRequest requisicao,
            string correlationId,
            string? autorizacao,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado.Sucesso());
    }

    private sealed class RepositorioNotaFake : INotaRepository
    {
        public IReadOnlyList<ItemNota>? UltimosItens { get; private set; }
        public long? UltimoAntesDoNumero { get; private set; }
        public int? UltimaQuantidade { get; private set; }
        public int ChamadasCriar { get; private set; }
        public int ChamadasSubstituir { get; private set; }
        public Resultado<IReadOnlyList<NotaFiscal>> ResultadoListagem { get; init; } =
            Resultado<IReadOnlyList<NotaFiscal>>.Sucesso([]);

        public Task<Resultado<NotaFiscal>> CriarAsync(
            Guid id,
            IReadOnlyList<ItemNota> itens,
            DateTimeOffset agora,
            CancellationToken cancellationToken)
        {
            ChamadasCriar++;
            UltimosItens = itens;
            return Task.FromResult(Restaurar(id, itens, agora));
        }

        public Task<Resultado<NotaFiscal>> ObterPorIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada));

        public Task<Resultado<IReadOnlyList<NotaFiscal>>> ListarAsync(
            long? antesDoNumero,
            int quantidade,
            CancellationToken cancellationToken)
        {
            UltimoAntesDoNumero = antesDoNumero;
            UltimaQuantidade = quantidade;
            return Task.FromResult(ResultadoListagem);
        }

        public Task<Resultado<NotaFiscal>> SubstituirItensAsync(
            Guid id,
            IReadOnlyList<ItemNota> itens,
            DateTimeOffset agora,
            CancellationToken cancellationToken)
        {
            ChamadasSubstituir++;
            UltimosItens = itens;
            return Task.FromResult(Restaurar(id, itens, agora));
        }

        public Task<Resultado> ExcluirAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Resultado.Falha(ErrosDominio.NotaNaoEncontrada));

        private static Resultado<NotaFiscal> Restaurar(
            Guid id,
            IReadOnlyList<ItemNota> itens,
            DateTimeOffset agora) =>
            NotaFiscal.Restaurar(id, 1, StatusNF.Aberta, itens, agora, agora, null);
    }
}
