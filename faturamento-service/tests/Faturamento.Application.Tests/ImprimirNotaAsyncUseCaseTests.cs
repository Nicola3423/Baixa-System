using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.Tests;

public sealed class ImprimirNotaAsyncUseCaseTests
{
    [Fact]
    public async Task ExecutarAsync_ValidaParametrosEEnfileiraComChaveDownstreamDeterministica()
    {
        var repositorio = new RepositorioAssincronoFake();
        var useCase = new ImprimirNotaAsyncUseCase(repositorio);
        var notaId = Guid.NewGuid();

        var idInvalido = await useCase.ExecutarAsync(Guid.Empty, "key-1", "corr-1", CancellationToken.None);
        Assert.Equal(ErrosDominio.IdNotaInvalido.Codigo, idInvalido.Erro.Codigo);

        var semChave = await useCase.ExecutarAsync(notaId, " ", "corr-1", CancellationToken.None);
        Assert.Equal(ErrosDominio.ChaveIdempotenciaObrigatoria.Codigo, semChave.Erro.Codigo);

        var chaveInvalida = await useCase.ExecutarAsync(notaId, new string('a', 256), "corr-1", CancellationToken.None);
        Assert.Equal(ErrosDominio.ChaveIdempotenciaInvalida.Codigo, chaveInvalida.Erro.Codigo);

        var chaveControle = await useCase.ExecutarAsync(notaId, "abc\ndef", "corr-1", CancellationToken.None);
        Assert.Equal(ErrosDominio.ChaveIdempotenciaInvalida.Codigo, chaveControle.Erro.Codigo);

        var ok = await useCase.ExecutarAsync(notaId, "  async-key-1  ", "corr-async", CancellationToken.None);
        Assert.True(ok.EhSucesso);
        Assert.Equal(notaId, ok.Valor!.NotaId);
        Assert.Equal("PROCESSANDO", ok.Valor.Status);
        Assert.Equal("corr-async", ok.Valor.CorrelationId);
        Assert.False(ok.Valor.Reexecutado);
        Assert.Equal("async-key-1", repositorio.UltimaChaveIdempotencia);
        Assert.Equal($"nf-impressao:{notaId:D}", repositorio.UltimaChaveDownstream);
        Assert.Equal(ImprimirNotaAsyncUseCase.CalcularHashRequisicao(notaId), repositorio.UltimoHash);

        repositorio.ResultadoSolicitacao = Resultado<ImpressaoAssincronaReserva>.Falha(ErrosDominio.ConflitoIdempotencia);
        var conflito = await useCase.ExecutarAsync(notaId, "async-key-1", "corr-async", CancellationToken.None);
        Assert.Equal(ErrosDominio.ConflitoIdempotencia.Codigo, conflito.Erro.Codigo);
    }

    [Fact]
    public async Task ImprimirNotaSincrono_FalhaAmbiguaEnfileiraReconciliacaoQuandoRepositorioAssincronoPresente()
    {
        var notaId = Guid.NewGuid();
        var agora = new DateTimeOffset(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);
        var item = ItemNota.Restaurar(Guid.NewGuid(), notaId, Guid.NewGuid(), "SKU-1", "Produto", 2, agora).Valor!;
        var nota = NotaFiscal.Restaurar(notaId, 10, StatusNF.Aberta, [item], agora, agora, null).Valor!;

        var repoSync = new RepositorioSyncFake(nota);
        var repoAsync = new RepositorioAssincronoFake();
        var client = new EstoqueClientFalhaAmbiguaFake();
        var useCase = new ImprimirNotaUseCase(repoSync, client, repoAsync);

        var resultado = await useCase.ExecutarAsync(
            notaId,
            "sync-key-reconcile",
            "corr-reconcile",
            "Bearer token",
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.TempoLimiteEstoque.Codigo, resultado.Erro.Codigo);
        Assert.Equal(1, repoSync.LiberacoesParaRetentativa);
        Assert.Equal(1, repoAsync.ChamadasReconciliacao);
        Assert.Equal($"nf-impressao:{notaId:D}", repoAsync.UltimaChaveDownstream);
    }

    private sealed class RepositorioAssincronoFake : IImpressaoAssincronaRepository
    {
        public Resultado<ImpressaoAssincronaReserva>? ResultadoSolicitacao { get; set; }
        public string? UltimaChaveIdempotencia { get; private set; }
        public string? UltimaChaveDownstream { get; private set; }
        public string? UltimoHash { get; private set; }
        public int ChamadasReconciliacao { get; private set; }

        public Task<Resultado<ImpressaoAssincronaReserva>> SolicitarImpressaoAssincronaAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            string chaveIdempotenciaDownstream,
            string correlationId,
            string? traceParent,
            string? traceState,
            CancellationToken cancellationToken)
        {
            UltimaChaveIdempotencia = chaveIdempotencia;
            UltimaChaveDownstream = chaveIdempotenciaDownstream;
            UltimoHash = hashRequisicao;
            return Task.FromResult(ResultadoSolicitacao ?? Resultado<ImpressaoAssincronaReserva>.Sucesso(
                new ImpressaoAssincronaReserva(notaFiscalId, 42, "PROCESSANDO", null, Reexecutado: false)));
        }

        public Task<Resultado<bool>> ConcluirPorEventoAsync(
            Guid mensagemId,
            Guid operacaoId,
            string correlationId,
            string? traceParent,
            string? traceState,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<bool>.Sucesso(true));

        public Task<Resultado<bool>> RegistrarRejeicaoPorEventoAsync(
            Guid mensagemId,
            Guid operacaoId,
            string codigoErro,
            string motivo,
            string correlationId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<bool>.Sucesso(true));

        public Task<Resultado> EnfileirarReconciliacaoAsync(
            Guid notaFiscalId,
            string chaveIdempotenciaDownstream,
            string correlationId,
            string? traceParent,
            string? traceState,
            CancellationToken cancellationToken)
        {
            ChamadasReconciliacao++;
            UltimaChaveDownstream = chaveIdempotenciaDownstream;
            return Task.FromResult(Resultado.Sucesso());
        }
    }

    private sealed class RepositorioSyncFake(NotaFiscal nota) : IImpressaoRepository
    {
        public int LiberacoesParaRetentativa { get; private set; }

        public Task<Resultado<ImpressaoReserva>> TentarReservarAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<ImpressaoReserva>.Sucesso(new ImpressaoReserva(nota, Reexecutado: false)));

        public Task<Resultado<NotaFiscal>> ConcluirAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<NotaFiscal>.Sucesso(nota));

        public Task<Resultado> RegistrarFalhaAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            Erro motivo,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado.Sucesso());

        public Task<Resultado> LiberarReservaParaRetentativaAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            CancellationToken cancellationToken)
        {
            LiberacoesParaRetentativa++;
            return Task.FromResult(Resultado.Sucesso());
        }
    }

    private sealed class EstoqueClientFalhaAmbiguaFake : IEstoqueClient
    {
        public Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
            IReadOnlyCollection<Guid> produtoIds,
            string correlationId,
            string? autorizacao,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso([]));

        public Task<Resultado> BaixarAsync(
            BaixaEstoqueRequest requisicao,
            string correlationId,
            string? autorizacao,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado.Falha(ErrosDominio.TempoLimiteEstoque));
    }
}
