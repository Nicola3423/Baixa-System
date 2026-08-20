using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;
using Estoque.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Estoque.Infrastructure.Repositories;

public sealed class EfProdutoRepository : IProdutoRepository
{
    private const int QueryTimeoutSeconds = 5;
    private const int MaxRepositoryPageSize = 101;
    private const string LockNotAvailableSqlState = "55P03";

    private readonly EstoqueDbContext _dbContext;

    public EfProdutoRepository(EstoqueDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Result<Produto>> CreateAsync(
        Produto produto,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        var record = ToRecord(produto);
        _dbContext.Produtos.Add(record);
        await _dbContext.SaveChangesAsync(timeoutToken).ConfigureAwait(false);
        return Map(record);
    }, cancellationToken);

    public Task<Result<Produto>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        var record = await _dbContext.Produtos
            .AsNoTracking()
            .SingleOrDefaultAsync(product => product.Id == id, timeoutToken)
            .ConfigureAwait(false);
        return record is null
            ? Result<Produto>.Failure(Errors.ProductNotFound)
            : Map(record);
    }, cancellationToken);

    public Task<Result<IReadOnlyList<Produto>>> ResolveActiveByIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0 || ids.Any(id => id == Guid.Empty))
        {
            return Task.FromResult(
                Result<IReadOnlyList<Produto>>.Failure(Errors.InvalidProductId));
        }

        var requestedIds = ids.ToArray();
        return ExecuteAsync<IReadOnlyList<Produto>>(async timeoutToken =>
        {
            // LINQ translates Contains(Guid[]) to PostgreSQL ANY, keeping this a
            // single set-based query. The final projection restores caller order.
            var records = await _dbContext.Produtos
                .AsNoTracking()
                .Where(product => requestedIds.Contains(product.Id))
                .ToListAsync(timeoutToken)
                .ConfigureAwait(false);
            if (records.Count != requestedIds.Length)
            {
                return Result<IReadOnlyList<Produto>>.Failure(Errors.ProductLookupIncomplete);
            }

            var byId = records.ToDictionary(product => product.Id);
            var products = new List<Produto>(requestedIds.Length);
            foreach (var requestedId in requestedIds)
            {
                if (!byId.TryGetValue(requestedId, out var record))
                {
                    return Result<IReadOnlyList<Produto>>.Failure(
                        Errors.ProductLookupIncomplete);
                }

                var mapped = Map(record);
                if (mapped.IsFailure)
                {
                    return Result<IReadOnlyList<Produto>>.Failure(mapped.Error);
                }

                products.Add(mapped.Value!);
            }

            return Result<IReadOnlyList<Produto>>.Success(products);
        }, cancellationToken);
    }

    public Task<Result<IReadOnlyList<Produto>>> ListActiveAsync(
        ProdutoCodigo? afterCodigo,
        int take,
        CancellationToken cancellationToken)
    {
        if (take is < 1 or > MaxRepositoryPageSize)
        {
            return Task.FromResult(
                Result<IReadOnlyList<Produto>>.Failure(Errors.InvalidPageSize));
        }

        return ExecuteAsync<IReadOnlyList<Produto>>(async timeoutToken =>
        {
            var query = _dbContext.Produtos.AsNoTracking();
            if (afterCodigo is not null)
            {
                query = query.Where(product =>
                    string.Compare(product.Codigo, afterCodigo.Value) > 0);
            }

            // deleted_at is supplied by the global query filter and intentionally
            // omitted from the projection, matching the covering index exactly.
            var rows = await query
                .OrderBy(product => product.Codigo)
                .Take(take)
                .Select(product => new ActiveProdutoRow(
                    product.Id,
                    product.Codigo,
                    product.Descricao,
                    product.Saldo,
                    product.Version,
                    product.CreatedAt,
                    product.UpdatedAt))
                .ToListAsync(timeoutToken)
                .ConfigureAwait(false);

            var products = new List<Produto>(rows.Count);
            foreach (var row in rows)
            {
                var mapped = Produto.Restore(
                    row.Id,
                    row.Codigo,
                    row.Descricao,
                    row.Saldo,
                    row.Version,
                    row.CreatedAt,
                    row.UpdatedAt,
                    deletedAt: null);
                if (mapped.IsFailure)
                {
                    return Result<IReadOnlyList<Produto>>.Failure(mapped.Error);
                }

                products.Add(mapped.Value!);
            }

            return Result<IReadOnlyList<Produto>>.Success(products);
        }, cancellationToken);
    }

    public Task<Result<Produto>> UpdateDetailsAsync(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        long expectedVersion,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(timeoutToken)
            .ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var affected = await _dbContext.Produtos
            .Where(product => product.Id == id && product.Version == expectedVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(product => product.Codigo, codigo.Value)
                .SetProperty(product => product.Descricao, descricao.Value)
                .SetProperty(product => product.Version, product => product.Version + 1)
                .SetProperty(product => product.UpdatedAt, now), timeoutToken)
            .ConfigureAwait(false);

        if (affected != 1)
        {
            var error = await DiagnoseMutationFailureAsync(
                id,
                expectedVersion,
                minimumStock: null,
                timeoutToken).ConfigureAwait(false);
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<Produto>.Failure(error);
        }

        var updated = await _dbContext.Produtos
            .AsNoTracking()
            .SingleAsync(product => product.Id == id, timeoutToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
        return Map(updated);
    }, cancellationToken);

    public Task<Result<Produto>> UpdateSaldoAsync(
        Guid id,
        long expectedVersion,
        int quantidade,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return Task.FromResult(Result<Produto>.Failure(Errors.InvalidProductId));
        }

        if (expectedVersion <= 0)
        {
            return Task.FromResult(Result<Produto>.Failure(Errors.InvalidVersion));
        }

        if (quantidade <= 0)
        {
            return Task.FromResult(Result<Produto>.Failure(Errors.InvalidDebitQuantity));
        }

        return ExecuteAsync(async timeoutToken =>
        {
            await using var transaction = await _dbContext.Database
                .BeginTransactionAsync(timeoutToken)
                .ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;
            var affected = await _dbContext.Produtos
                .Where(product =>
                    product.Id == id &&
                    product.Version == expectedVersion &&
                    product.Saldo >= quantidade)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(product => product.Saldo, product => product.Saldo - quantidade)
                    .SetProperty(product => product.Version, product => product.Version + 1)
                    .SetProperty(product => product.UpdatedAt, now), timeoutToken)
                .ConfigureAwait(false);

            if (affected != 1)
            {
                var error = await DiagnoseMutationFailureAsync(
                    id,
                    expectedVersion,
                    quantidade,
                    timeoutToken).ConfigureAwait(false);
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<Produto>.Failure(error);
            }

            var updated = await _dbContext.Produtos
                .AsNoTracking()
                .SingleAsync(product => product.Id == id, timeoutToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
            return Map(updated);
        }, cancellationToken);
    }

    public async Task<Result> SoftDeleteAsync(
        Guid id,
        long expectedVersion,
        CancellationToken cancellationToken)
    {
        var outcome = await ExecuteAsync<bool>(async timeoutToken =>
        {
            var now = DateTimeOffset.UtcNow;
            var affected = await _dbContext.Produtos
                .Where(product => product.Id == id && product.Version == expectedVersion)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(product => product.DeletedAt, now)
                    .SetProperty(product => product.UpdatedAt, now)
                    .SetProperty(product => product.Version, product => product.Version + 1),
                    timeoutToken)
                .ConfigureAwait(false);
            if (affected == 1)
            {
                return Result<bool>.Success(true);
            }

            var error = await DiagnoseMutationFailureAsync(
                id,
                expectedVersion,
                minimumStock: null,
                timeoutToken).ConfigureAwait(false);
            return Result<bool>.Failure(error);
        }, cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess
            ? Result.Success()
            : Result.Failure(outcome.Error);
    }

    private async Task<Error> DiagnoseMutationFailureAsync(
        Guid id,
        long expectedVersion,
        int? minimumStock,
        CancellationToken cancellationToken)
    {
        var current = await _dbContext.Produtos
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(product => product.Id == id)
            .Select(product => new
            {
                product.Version,
                product.Saldo,
                product.DeletedAt,
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (current is null || current.DeletedAt.HasValue)
        {
            return Errors.ProductNotFound;
        }

        if (current.Version != expectedVersion)
        {
            return Errors.VersionConflict;
        }

        if (minimumStock.HasValue && current.Saldo < minimumStock.Value)
        {
            return Errors.InsufficientStock;
        }

        return Errors.ConcurrentChange;
    }

    private static ProdutoRecord ToRecord(Produto produto) => new()
    {
        Id = produto.Id,
        Codigo = produto.Codigo.Value,
        Descricao = produto.Descricao.Value,
        Saldo = produto.Saldo,
        Version = produto.Version,
        CreatedAt = produto.CreatedAt,
        UpdatedAt = produto.UpdatedAt,
        DeletedAt = produto.DeletedAt,
    };

    private static Result<Produto> Map(ProdutoRecord record) => Produto.Restore(
        record.Id,
        record.Codigo,
        record.Descricao,
        record.Saldo,
        record.Version,
        record.CreatedAt,
        record.UpdatedAt,
        record.DeletedAt);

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
            postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                postgres.ConstraintName,
                "ux_produtos_codigo_ativos_covering",
                StringComparison.Ordinal))
        {
            return Result<T>.Failure(Errors.DuplicateProductCode);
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
            postgres.SqlState is PostgresErrorCodes.UniqueViolation or
                PostgresErrorCodes.CheckViolation)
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

    private sealed record ActiveProdutoRow(
        Guid Id,
        string Codigo,
        string Descricao,
        int Saldo,
        long Version,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);
}
