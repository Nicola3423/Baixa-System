using System.Text.Json;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Estoque.Infrastructure.Repositories;

public sealed class EfEstoqueBaixaRepository : IEstoqueBaixaRepository
{
    private const int TempoLimiteConsultaSegundos = 5;
    private const string Escopo = "faturamento.nota-fiscal.imprimir";
    private const string CodigoSqlBloqueioIndisponivel = "55P03";

    private static readonly JsonSerializerOptions OpcoesJson =
        new(JsonSerializerDefaults.Web);

    private readonly EstoqueDbContext _dbContext;

    public EfEstoqueBaixaRepository(EstoqueDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Resultado<BaixaEstoqueResultado>> BaixarEmLoteAsync(
        Guid operacaoId,
        string chaveIdempotencia,
        string hashRequisicao,
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        await using var transacao = await _dbContext.Database
            .BeginTransactionAsync(tokenLimite)
            .ConfigureAwait(false);

        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM idempotency_keys
            WHERE scope = {Escopo}
              AND idempotency_key = {chaveIdempotencia}
              AND expires_at <= clock_timestamp();
            """, tokenLimite).ConfigureAwait(false);

        var inseridos = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO idempotency_keys (
                scope,
                idempotency_key,
                request_hash,
                status,
                resource_id,
                locked_until,
                expires_at
            )
            VALUES (
                {Escopo},
                {chaveIdempotencia},
                {hashRequisicao},
                'PROCESSING',
                {operacaoId},
                clock_timestamp() + INTERVAL '30 seconds',
                clock_timestamp() + INTERVAL '24 hours'
            )
            ON CONFLICT (scope, idempotency_key) DO NOTHING;
            """, tokenLimite).ConfigureAwait(false);

        if (inseridos == 0)
        {
            var linhasExistentes = await _dbContext.ChavesIdempotencia
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM idempotency_keys
                    WHERE scope = {Escopo}
                      AND idempotency_key = {chaveIdempotencia}
                    FOR UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(tokenLimite)
                .ConfigureAwait(false);
            var existente = linhasExistentes.SingleOrDefault();

            if (existente is null)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<BaixaEstoqueResultado>.Falha(
                    ErrosDominio.ViolacaoInvariantePersistencia);
            }

            if (!string.Equals(existente.HashRequisicao, hashRequisicao, StringComparison.Ordinal) ||
                existente.RecursoId != operacaoId)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ConflitoIdempotencia);
            }

            if (string.Equals(existente.Status, "COMPLETED", StringComparison.Ordinal))
            {
                var replay = DesserializarComprovante(
                    existente.StatusResposta,
                    existente.CorpoResposta);
                if (replay.EhFalha)
                {
                    await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                    return replay;
                }

                await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<BaixaEstoqueResultado>.Sucesso(
                    replay.Valor! with { Reexecutado = true });
            }

            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.IdempotenciaEmAndamento);
        }

        var idsProdutos = itens.Select(item => item.ProdutoId).ToArray();
        var produtos = await _dbContext.Produtos
            .FromSqlInterpolated($"""
                SELECT *
                FROM produtos
                WHERE id = ANY ({idsProdutos})
                  AND deleted_at IS NULL
                ORDER BY id
                FOR UPDATE
                """)
            .IgnoreQueryFilters()
            .ToListAsync(tokenLimite)
            .ConfigureAwait(false);

        if (produtos.Count != itens.Count)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ProdutoNaoEncontrado);
        }

        var produtosPorId = produtos.ToDictionary(produto => produto.Id);
        foreach (var item in itens)
        {
            if (!produtosPorId.TryGetValue(item.ProdutoId, out var produto))
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ProdutoNaoEncontrado);
            }

            if (produto.Saldo < item.Quantidade)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.SaldoInsuficiente);
            }
        }

        var agora = DateTimeOffset.UtcNow;
        foreach (var item in itens)
        {
            var produto = produtosPorId[item.ProdutoId];
            produto.Saldo -= item.Quantidade;
            produto.Versao++;
            produto.AtualizadoEm = agora;
        }

        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);

        var comprovante = new BaixaEstoqueResultado(
            operacaoId,
            produtos
                .OrderBy(produto => produto.Id)
                .Select(produto => new BaixaEstoqueItemResultado(
                    produto.Id,
                    produto.Saldo,
                    produto.Versao))
                .ToArray(),
            Reexecutado: false);
        var corpoResposta = JsonSerializer.Serialize(
            new ComprovanteArmazenado(comprovante.OperacaoId, comprovante.Itens),
            OpcoesJson);
        const string cabecalhosResposta = "{}";

        var concluidos = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE idempotency_keys
            SET status = 'COMPLETED',
                response_status = 200,
                response_headers = CAST({cabecalhosResposta} AS jsonb),
                response_body = CAST({corpoResposta} AS jsonb),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = {Escopo}
              AND idempotency_key = {chaveIdempotencia}
              AND request_hash = {hashRequisicao}
              AND status = 'PROCESSING';
            """, tokenLimite).ConfigureAwait(false);

        if (concluidos != 1)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<BaixaEstoqueResultado>.Falha(
                ErrosDominio.ViolacaoInvariantePersistencia);
        }

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<BaixaEstoqueResultado>.Sucesso(comprovante);
    }, cancellationToken);

    private static Resultado<BaixaEstoqueResultado> DesserializarComprovante(
        short? statusResposta,
        string? corpoResposta)
    {
        if (statusResposta != 200 || string.IsNullOrWhiteSpace(corpoResposta))
        {
            return Resultado<BaixaEstoqueResultado>.Falha(
                ErrosDominio.ViolacaoInvariantePersistencia);
        }

        try
        {
            var armazenado = JsonSerializer.Deserialize<ComprovanteArmazenado>(corpoResposta, OpcoesJson);
            if (armazenado is null || armazenado.OperacaoId == Guid.Empty || armazenado.Itens is null)
            {
                return Resultado<BaixaEstoqueResultado>.Falha(
                    ErrosDominio.ViolacaoInvariantePersistencia);
            }

            return Resultado<BaixaEstoqueResultado>.Sucesso(new BaixaEstoqueResultado(
                armazenado.OperacaoId,
                armazenado.Itens,
                Reexecutado: true));
        }
        catch (JsonException)
        {
            return Resultado<BaixaEstoqueResultado>.Falha(
                ErrosDominio.ViolacaoInvariantePersistencia);
        }
    }

    private static async Task<Resultado<T>> ExecutarAsync<T>(
        Func<CancellationToken, Task<Resultado<T>>> operacao,
        CancellationToken cancellationToken)
    {
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));

        try
        {
            return await operacao(tempoLimite.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Resultado<T>.Falha(ErrosDominio.RequisicaoCancelada);
        }
        catch (OperationCanceledException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Resultado<T>.Falha(ErrosDominio.AlteracaoConcorrente);
        }
        catch (Exception excecao) when (
            EncontrarExcecaoPostgres(excecao) is { } postgres &&
            (postgres.SqlState == PostgresErrorCodes.QueryCanceled ||
             postgres.SqlState == CodigoSqlBloqueioIndisponivel))
        {
            return Resultado<T>.Falha(cancellationToken.IsCancellationRequested
                ? ErrosDominio.RequisicaoCancelada
                : ErrosDominio.TempoLimiteBanco);
        }
        catch (Exception excecao) when (
            EncontrarExcecaoPostgres(excecao) is { } postgres &&
            postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                postgres.ConstraintName,
                "ux_idempotency_keys_scope_resource_active",
                StringComparison.Ordinal))
        {
            return Resultado<T>.Falha(ErrosDominio.ConflitoIdempotencia);
        }
        catch (Exception excecao) when (
            EncontrarExcecaoPostgres(excecao) is { } postgres &&
            postgres.SqlState is PostgresErrorCodes.CheckViolation or
                PostgresErrorCodes.UniqueViolation)
        {
            return Resultado<T>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }
        catch (TimeoutException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException excecao) when (ContemTimeout(excecao))
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
        catch (DbUpdateException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
    }

    private static PostgresException? EncontrarExcecaoPostgres(Exception excecao)
    {
        for (Exception? atual = excecao; atual is not null; atual = atual.InnerException)
        {
            if (atual is PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }

    private static bool ContemTimeout(Exception excecao)
    {
        for (Exception? atual = excecao; atual is not null; atual = atual.InnerException)
        {
            if (atual is TimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record ComprovanteArmazenado(
        Guid OperacaoId,
        IReadOnlyList<BaixaEstoqueItemResultado> Itens);
}
