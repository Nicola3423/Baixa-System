using Estoque.Domain.Common;
using Estoque.Infrastructure.Messaging;
using Estoque.Infrastructure.Persistence;
using Estoque.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Estoque.Infrastructure.Tests.Persistence;

public sealed class PostgresErrorTranslatorTests
{
    [Fact]
    public async Task ExecutarComTempoLimiteAsync_TraduzCancelamentoTimeoutConcorrenciaENpgsql()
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

        var concorrencia = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new DbUpdateConcurrencyException("conflito"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.AlteracaoConcorrente, concorrencia.Erro);

        var timeout = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new TimeoutException("timeout"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, timeout.Erro);

        var npgsqlTimeout = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new NpgsqlException("io", new TimeoutException()),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, npgsqlTimeout.Erro);

        var npgsqlIndisponivel = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new NpgsqlException("down"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.BancoIndisponivel, npgsqlIndisponivel.Erro);

        var dbUpdateGenerico = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new DbUpdateException("generic"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.BancoIndisponivel, dbUpdateGenerico.Erro);
    }

    [Fact]
    public async Task ExecutarComTempoLimiteAsync_TraduzCodigosSqlPostgresEClassificaTransitorias()
    {
        var codigoDuplicado = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw new DbUpdateException(
                "unique",
                CriarPostgresException(PostgresErrorCodes.UniqueViolation, "ux_produtos_codigo_ativos_covering")),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.CodigoProdutoDuplicado, codigoDuplicado.Erro);

        var conflitoIdempotencia = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(
                PostgresErrorCodes.UniqueViolation,
                "ux_idempotency_keys_scope_resource_active"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.ConflitoIdempotencia, conflitoIdempotencia.Erro);

        var uniqueGenerico = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(PostgresErrorCodes.UniqueViolation, "outra_constraint"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.ViolacaoInvariantePersistencia, uniqueGenerico.Erro);

        var checkViolation = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(PostgresErrorCodes.CheckViolation),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.ViolacaoInvariantePersistencia, checkViolation.Erro);

        var queryCanceled = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException(PostgresErrorCodes.QueryCanceled),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.TempoLimiteBanco, queryCanceled.Erro);

        var outroPg = await PostgresErrorTranslator.ExecutarComTempoLimiteAsync<int>(
            _ => throw CriarPostgresException("08006"),
            CancellationToken.None);
        Assert.Equal(ErrosDominio.BancoIndisponivel, outroPg.Erro);

        Assert.True(PostgresErrorTranslator.EhExcecaoTransitoria(new TimeoutException()));
        Assert.True(PostgresErrorTranslator.EhExcecaoTransitoria(CriarPostgresException("40P01")));
        Assert.False(PostgresErrorTranslator.EhExcecaoTransitoria(new InvalidOperationException()));
    }

    [Fact]
    public void ProdutoOutboxFactory_CriaMensagemOutboxPendenteComMetadadosDoProduto()
    {
        var agora = DateTimeOffset.UtcNow;
        var produto = new ProdutoRegistro
        {
            Id = Guid.NewGuid(),
            Codigo = "SKU-OUTBOX",
            Descricao = "Produto Teste",
            Saldo = 12,
            Versao = 3,
            CriadoEm = agora,
            AtualizadoEm = agora,
        };

        var outbox = ProdutoOutboxFactory.CriarEventoProduto(
            produto,
            MessagingTopology.RkProdutoAtualizado,
            "UPDATED",
            agora);

        Assert.NotEqual(Guid.Empty, outbox.Id);
        Assert.Equal(MessagingTopology.RkProdutoAtualizado, outbox.TipoEvento);
        Assert.Equal(MessagingTopology.RkProdutoAtualizado, outbox.ChaveRoteamento);
        Assert.Equal(produto.Id, outbox.AgregadoId);
        Assert.Equal("PENDING", outbox.Status);
        Assert.Equal(0, outbox.Tentativas);
        Assert.Contains("SKU-OUTBOX", outbox.Payload, StringComparison.Ordinal);
        Assert.Contains("UPDATED", outbox.Payload, StringComparison.Ordinal);
    }

    private static PostgresException CriarPostgresException(string sqlState, string? constraintName = null) =>
        new("erro postgres", "ERROR", "ERROR", sqlState, constraintName: constraintName);
}
