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
    private const int QueryTimeoutSeconds = 5;
    private const string Scope = "faturamento.nota-fiscal.imprimir";
    private const string LockNotAvailableSqlState = "55P03";

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly EstoqueDbContext _dbContext;

    public EfEstoqueBaixaRepository(EstoqueDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Result<BaixaEstoqueResultado>> DebitBatchAsync(
        Guid operacaoId,
        string idempotencyKey,
        string requestHash,
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(timeoutToken)
            .ConfigureAwait(false);

        await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM idempotency_keys
            WHERE scope = {Scope}
              AND idempotency_key = {idempotencyKey}
              AND expires_at <= clock_timestamp();
            """, timeoutToken).ConfigureAwait(false);

        var inserted = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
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
                {Scope},
                {idempotencyKey},
                {requestHash},
                'PROCESSING',
                {operacaoId},
                clock_timestamp() + INTERVAL '30 seconds',
                clock_timestamp() + INTERVAL '24 hours'
            )
            ON CONFLICT (scope, idempotency_key) DO NOTHING;
            """, timeoutToken).ConfigureAwait(false);

        if (inserted == 0)
        {
            var existingRows = await _dbContext.IdempotencyKeys
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM idempotency_keys
                    WHERE scope = {Scope}
                      AND idempotency_key = {idempotencyKey}
                    FOR UPDATE
                    """)
                .AsNoTracking()
                .ToListAsync(timeoutToken)
                .ConfigureAwait(false);
            var existing = existingRows.SingleOrDefault();

            if (existing is null)
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<BaixaEstoqueResultado>.Failure(
                    Errors.PersistenceInvariantViolation);
            }

            if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal) ||
                existing.ResourceId != operacaoId)
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<BaixaEstoqueResultado>.Failure(Errors.IdempotencyConflict);
            }

            if (string.Equals(existing.Status, "COMPLETED", StringComparison.Ordinal))
            {
                var replay = DeserializeReceipt(
                    existing.ResponseStatus,
                    existing.ResponseBody);
                if (replay.IsFailure)
                {
                    await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                    return replay;
                }

                await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
                return Result<BaixaEstoqueResultado>.Success(
                    replay.Value! with { Replayed = true });
            }

            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<BaixaEstoqueResultado>.Failure(Errors.IdempotencyInProgress);
        }

        var productIds = itens.Select(item => item.ProdutoId).ToArray();
        var products = await _dbContext.Produtos
            .FromSqlInterpolated($"""
                SELECT *
                FROM produtos
                WHERE id = ANY ({productIds})
                  AND deleted_at IS NULL
                ORDER BY id
                FOR UPDATE
                """)
            .IgnoreQueryFilters()
            .ToListAsync(timeoutToken)
            .ConfigureAwait(false);

        if (products.Count != itens.Count)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<BaixaEstoqueResultado>.Failure(Errors.ProductNotFound);
        }

        var productsById = products.ToDictionary(product => product.Id);
        foreach (var item in itens)
        {
            if (!productsById.TryGetValue(item.ProdutoId, out var product))
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<BaixaEstoqueResultado>.Failure(Errors.ProductNotFound);
            }

            if (product.Saldo < item.Quantidade)
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<BaixaEstoqueResultado>.Failure(Errors.InsufficientStock);
            }
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var item in itens)
        {
            var product = productsById[item.ProdutoId];
            product.Saldo -= item.Quantidade;
            product.Version++;
            product.UpdatedAt = now;
        }

        await _dbContext.SaveChangesAsync(timeoutToken).ConfigureAwait(false);

        var receipt = new BaixaEstoqueResultado(
            operacaoId,
            products
                .OrderBy(product => product.Id)
                .Select(product => new BaixaEstoqueItemResultado(
                    product.Id,
                    product.Saldo,
                    product.Version))
                .ToArray(),
            Replayed: false);
        var responseBody = JsonSerializer.Serialize(
            new StoredReceipt(receipt.OperacaoId, receipt.Itens),
            JsonOptions);
        const string responseHeaders = "{}";

        var completed = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE idempotency_keys
            SET status = 'COMPLETED',
                response_status = 200,
                response_headers = CAST({responseHeaders} AS jsonb),
                response_body = CAST({responseBody} AS jsonb),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = {Scope}
              AND idempotency_key = {idempotencyKey}
              AND request_hash = {requestHash}
              AND status = 'PROCESSING';
            """, timeoutToken).ConfigureAwait(false);

        if (completed != 1)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<BaixaEstoqueResultado>.Failure(
                Errors.PersistenceInvariantViolation);
        }

        await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
        return Result<BaixaEstoqueResultado>.Success(receipt);
    }, cancellationToken);

    private static Result<BaixaEstoqueResultado> DeserializeReceipt(
        short? responseStatus,
        string? responseBody)
    {
        if (responseStatus != 200 || string.IsNullOrWhiteSpace(responseBody))
        {
            return Result<BaixaEstoqueResultado>.Failure(
                Errors.PersistenceInvariantViolation);
        }

        try
        {
            var stored = JsonSerializer.Deserialize<StoredReceipt>(responseBody, JsonOptions);
            if (stored is null || stored.OperacaoId == Guid.Empty || stored.Itens is null)
            {
                return Result<BaixaEstoqueResultado>.Failure(
                    Errors.PersistenceInvariantViolation);
            }

            return Result<BaixaEstoqueResultado>.Success(new BaixaEstoqueResultado(
                stored.OperacaoId,
                stored.Itens,
                Replayed: true));
        }
        catch (JsonException)
        {
            return Result<BaixaEstoqueResultado>.Failure(
                Errors.PersistenceInvariantViolation);
        }
    }

    private static async Task<Result<T>> ExecuteAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(QueryTimeoutSeconds));

        try
        {
            return await operation(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result<T>.Failure(Errors.RequestCancelled);
        }
        catch (OperationCanceledException)
        {
            return Result<T>.Failure(Errors.DatabaseTimeout);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<T>.Failure(Errors.ConcurrentChange);
        }
        catch (Exception exception) when (
            FindPostgresException(exception) is { } postgres &&
            (postgres.SqlState == PostgresErrorCodes.QueryCanceled ||
             postgres.SqlState == LockNotAvailableSqlState))
        {
            return Result<T>.Failure(cancellationToken.IsCancellationRequested
                ? Errors.RequestCancelled
                : Errors.DatabaseTimeout);
        }
        catch (Exception exception) when (
            FindPostgresException(exception) is { } postgres &&
            postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                postgres.ConstraintName,
                "ux_idempotency_keys_scope_resource_active",
                StringComparison.Ordinal))
        {
            return Result<T>.Failure(Errors.IdempotencyConflict);
        }
        catch (Exception exception) when (
            FindPostgresException(exception) is { } postgres &&
            postgres.SqlState is PostgresErrorCodes.CheckViolation or
                PostgresErrorCodes.UniqueViolation)
        {
            return Result<T>.Failure(Errors.PersistenceInvariantViolation);
        }
        catch (TimeoutException)
        {
            return Result<T>.Failure(Errors.DatabaseTimeout);
        }
        catch (NpgsqlException exception) when (ContainsTimeout(exception))
        {
            return Result<T>.Failure(Errors.DatabaseTimeout);
        }
        catch (NpgsqlException)
        {
            return Result<T>.Failure(Errors.DatabaseUnavailable);
        }
        catch (DbUpdateException)
        {
            return Result<T>.Failure(Errors.DatabaseUnavailable);
        }
    }

    private static PostgresException? FindPostgresException(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }

    private static bool ContainsTimeout(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is TimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record StoredReceipt(
        Guid OperacaoId,
        IReadOnlyList<BaixaEstoqueItemResultado> Itens);
}
