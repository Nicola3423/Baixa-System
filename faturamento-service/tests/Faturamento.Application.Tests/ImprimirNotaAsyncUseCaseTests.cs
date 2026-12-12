using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;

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
    public async Task ObterStatusAsync_ValidaIdERetornaEstadoConsolidado()
    {
        var repositorio = new RepositorioAssincronoFake();
        var useCase = new ImprimirNotaAsyncUseCase(repositorio);
        var notaId = Guid.NewGuid();

        var invalido = await useCase.ObterStatusAsync(Guid.Empty, CancellationToken.None);
        Assert.Equal(ErrosDominio.IdNotaInvalido, invalido.Erro);

        var status = await useCase.ObterStatusAsync(notaId, CancellationToken.None);
        Assert.True(status.EhSucesso);
        Assert.Equal("PROCESSANDO", status.Valor!.StatusImpressao);
    }

    private sealed class RepositorioAssincronoFake : IImpressaoAssincronaRepository
    {
        public Resultado<ImpressaoAssincronaReserva>? ResultadoSolicitacao { get; set; }
        public string? UltimaChaveIdempotencia { get; private set; }
        public string? UltimaChaveDownstream { get; private set; }
        public string? UltimoHash { get; private set; }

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

        public Task<Resultado<StatusImpressaoNotaDto>> ObterStatusImpressaoAsync(
            Guid notaFiscalId,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<StatusImpressaoNotaDto>.Sucesso(
                new StatusImpressaoNotaDto(notaFiscalId, 42, "ABERTA", "PROCESSANDO", null, null, null)));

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
    }
}
