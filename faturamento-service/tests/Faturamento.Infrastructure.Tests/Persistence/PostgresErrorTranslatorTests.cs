using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Faturamento.Infrastructure.Tests.Persistence;

public sealed class PostgresErrorTranslatorTests
{
    [Fact]
    public async Task ExecutarComTempoLimiteAsync_TraduzCancelamentoTimeoutConcorrenciaEExcecoesPostgres()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var cancelado = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            token => throw new OperationCanceledException(token),
            cts.Token);
        Assert.Equal(ErrosDominio.RequisicaoCancelada, cancelado.Erro);

        var timeoutCancel = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new OperationCanceledException(),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, timeoutCancel.Erro);

        var idempotenciaEmAndamento = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(
                PostgresErrorCodes.UniqueViolation,
                "ux_idempotency_keys_processing_resource"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.IdempotenciaEmAndamento, idempotenciaEmAndamento.Erro);

        var deadlock = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new DbUpdateException("deadlock", CriarPostgresException("40P01")),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.AlteracaoConcorrenteNota, deadlock.Erro);

        var queryCanceled = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(PostgresErrorCodes.QueryCanceled),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, queryCanceled.Erro);

        var invariante = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(PostgresErrorCodes.CheckViolation),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.ViolacaoInvariantePersistencia, invariante.Erro);

        var timeout = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new TimeoutException(),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, timeout.Erro);

        var npgsqlCancel = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new NpgsqlException("canceled"),
            cts.Token);
        Assert.Equal(ErrosDominio.RequisicaoCancelada, npgsqlCancel.Erro);

        var npgsqlTimeout = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new NpgsqlException("io", new TimeoutException()),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, npgsqlTimeout.Erro);

        var npgsqlDown = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new NpgsqlException("down"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.BancoIndisponivel, npgsqlDown.Erro);

        var desconhecida = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync(
            _ => throw new InvalidOperationException("unexpected"),
            CancellationToken.None,
            capturarExcecaoDesconhecida: true);
        Assert.Equal(ErrosDominio.ViolacaoInvariantePersistencia, desconhecida.Erro);

        var okNaoGenerico = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync(
            _ => Task.FromResult(Resultado.Sucesso()),
            CancellationToken.None);
        Assert.True(okNaoGenerico.EhSucesso);
    }

    [Fact]
    public void ImpressaoSqlHelperEMensageriaQueries_MapeiamStatusEAgregamItens()
    {
        Assert.Equal((short)400, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.Validacao));
        Assert.Equal((short)404, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.NaoEncontrado));
        Assert.Equal((short)409, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.Conflito));
        Assert.Equal((short)422, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.SaldoInsuficiente));
        Assert.Equal((short)503, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.DependenciaIndisponivel));
        Assert.Equal((short)408, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.Cancelado));
        Assert.Equal((short)500, ImpressaoSqlHelper.ObterStatusResposta(TipoErro.Inesperado));

        var notaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var item1 = ItemNota.Restaurar(Guid.NewGuid(), notaId, produtoId, "SKU-1", "Item 1", 3, DateTimeOffset.UtcNow).Valor!;
        var item2 = ItemNota.Restaurar(Guid.NewGuid(), notaId, produtoId, "SKU-1", "Item 1", 4, DateTimeOffset.UtcNow).Valor!;

        var agregados = ImpressaoMensageriaQueries.AgregarItensEvento([item1, item2]);
        Assert.True(agregados.EhSucesso);
        var unico = Assert.Single(agregados.Valor!);
        Assert.Equal(produtoId, unico.ProdutoId);
        Assert.Equal(7, unico.Quantidade);

        var overflow1 = ItemNota.Restaurar(Guid.NewGuid(), notaId, produtoId, "SKU-1", "Item 1", int.MaxValue, DateTimeOffset.UtcNow).Valor!;
        var overflow2 = ItemNota.Restaurar(Guid.NewGuid(), notaId, produtoId, "SKU-1", "Item 1", 1, DateTimeOffset.UtcNow).Valor!;
        var falhaOverflow = ImpressaoMensageriaQueries.AgregarItensEvento([overflow1, overflow2]);
        Assert.Equal(ErrosDominio.QuantidadeItemInvalida, falhaOverflow.Erro);
    }

    private static PostgresException CriarPostgresException(string sqlState, string? constraintName = null) =>
        new("erro postgres", "ERROR", "ERROR", sqlState, constraintName: constraintName);
}
