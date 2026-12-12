using System.Text.Json;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Estoque.Infrastructure.Repositories;

public sealed class EfEstoqueBaixaRepository : IEstoqueBaixaRepository
{
    private const string Escopo = "faturamento.nota-fiscal.imprimir";
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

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
        CancellationToken cancellationToken) =>
        PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
        {
            await using var transacao = await _dbContext.Database
                .BeginTransactionAsync(tokenLimite)
                .ConfigureAwait(false);

            var resultado = await ExecutarNaTransacaoAtivaAsync(
                operacaoId,
                chaveIdempotencia,
                hashRequisicao,
                itens,
                DateTimeOffset.UtcNow,
                tokenLimite).ConfigureAwait(false);

            if (resultado.EhFalha)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return resultado;
            }

            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return resultado;
        }, cancellationToken);

    internal async Task<Resultado<BaixaEstoqueResultado>> ExecutarNaTransacaoAtivaAsync(
        Guid operacaoId,
        string chaveIdempotencia,
        string hashRequisicao,
        IReadOnlyList<BaixaEstoqueItem> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken)
    {
        var reservaExistente = await ReservarOuCarregarIdempotenciaAsync(
            operacaoId,
            chaveIdempotencia,
            hashRequisicao,
            cancellationToken).ConfigureAwait(false);
        if (reservaExistente.HasValue)
        {
            return reservaExistente.Value;
        }

        var produtos = await BloquearEValidarProdutosAsync(itens, cancellationToken)
            .ConfigureAwait(false);
        if (produtos.EhFalha)
        {
            return Resultado<BaixaEstoqueResultado>.Falha(produtos.Erro);
        }

        var comprovante = await AplicarDebitosEConcluirAsync(
            operacaoId,
            chaveIdempotencia,
            hashRequisicao,
            itens,
            produtos.Valor!,
            agora,
            cancellationToken).ConfigureAwait(false);
        return comprovante;
    }

    private async Task<Resultado<BaixaEstoqueResultado>?> ReservarOuCarregarIdempotenciaAsync(
        Guid operacaoId,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken)
    {
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM idempotency_keys
            WHERE scope = {Escopo}
              AND idempotency_key = {chaveIdempotencia}
              AND expires_at <= clock_timestamp();
            """, cancellationToken).ConfigureAwait(false);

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
            """, cancellationToken).ConfigureAwait(false);

        if (inseridos == 1)
        {
            return null;
        }

        var linhasExistentes = await _dbContext.ChavesIdempotencia
            .FromSqlInterpolated($"""
                SELECT *
                FROM idempotency_keys
                WHERE scope = {Escopo}
                  AND idempotency_key = {chaveIdempotencia}
                FOR UPDATE
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existente = linhasExistentes.SingleOrDefault();

        if (existente is null)
        {
            return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        if (!string.Equals(existente.HashRequisicao, hashRequisicao, StringComparison.Ordinal) ||
            existente.RecursoId != operacaoId)
        {
            return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ConflitoIdempotencia);
        }

        if (string.Equals(existente.Status, "COMPLETED", StringComparison.Ordinal))
        {
            return DesserializarComprovante(existente.StatusResposta, existente.CorpoResposta);
        }

        return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.IdempotenciaEmAndamento);
    }

    private async Task<Resultado<List<ProdutoRegistro>>> BloquearEValidarProdutosAsync(
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken)
    {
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
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (produtos.Count != itens.Count)
        {
            return Resultado<List<ProdutoRegistro>>.Falha(ErrosDominio.ProdutoNaoEncontrado);
        }

        var produtosPorId = produtos.ToDictionary(produto => produto.Id);
        foreach (var item in itens)
        {
            if (!produtosPorId.TryGetValue(item.ProdutoId, out var produto))
            {
                return Resultado<List<ProdutoRegistro>>.Falha(ErrosDominio.ProdutoNaoEncontrado);
            }

            if (produto.Saldo < item.Quantidade)
            {
                return Resultado<List<ProdutoRegistro>>.Falha(ErrosDominio.SaldoInsuficiente);
            }
        }

        return Resultado<List<ProdutoRegistro>>.Sucesso(produtos);
    }

    private async Task<Resultado<BaixaEstoqueResultado>> AplicarDebitosEConcluirAsync(
        Guid operacaoId,
        string chaveIdempotencia,
        string hashRequisicao,
        IReadOnlyList<BaixaEstoqueItem> itens,
        List<ProdutoRegistro> produtos,
        DateTimeOffset agora,
        CancellationToken cancellationToken)
    {
        var produtosPorId = produtos.ToDictionary(produto => produto.Id);
        foreach (var item in itens)
        {
            var produto = produtosPorId[item.ProdutoId];
            produto.Saldo -= item.Quantidade;
            produto.Versao++;
            produto.AtualizadoEm = agora;
        }

        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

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
            """, cancellationToken).ConfigureAwait(false);

        return concluidos == 1
            ? Resultado<BaixaEstoqueResultado>.Sucesso(comprovante)
            : Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
    }

    private static Resultado<BaixaEstoqueResultado> DesserializarComprovante(
        short? statusResposta,
        string? corpoResposta)
    {
        if (statusResposta != 200 || string.IsNullOrWhiteSpace(corpoResposta))
        {
            return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        try
        {
            var armazenado = JsonSerializer.Deserialize<ComprovanteArmazenado>(
                corpoResposta,
                OpcoesJson);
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
            return Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }
    }

    private sealed record ComprovanteArmazenado(
        Guid OperacaoId,
        IReadOnlyList<BaixaEstoqueItemResultado> Itens);
}
