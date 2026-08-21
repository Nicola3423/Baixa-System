using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Faturamento.Infrastructure.Repositories;

public sealed class EfNotaRepository : INotaRepository
{
    private const int QueryTimeoutSeconds = 5;
    private readonly FaturamentoDbContext _dbContext;

    public EfNotaRepository(FaturamentoDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Result<NotaFiscal>> CreateAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset now,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        var row = new NotaFiscalRecord
        {
            Id = id,
            Status = StatusNF.Aberta.ToDatabaseValue(),
            CreatedAt = now,
            UpdatedAt = now,
        };
        foreach (var item in itens)
        {
            row.Itens.Add(ToRecord(item));
        }

        _dbContext.NotasFiscais.Add(row);
        await _dbContext.SaveChangesAsync(timeoutToken).ConfigureAwait(false);
        return Restore(row, row.Itens);
    }, cancellationToken);

    public Task<Result<NotaFiscal>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        // LINQ 1: read-only invoice lookup. AsNoTracking removes change-tracker cost.
        var row = await _dbContext.NotasFiscais
            .AsNoTracking()
            .SingleOrDefaultAsync(nota => nota.Id == id, timeoutToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return Result<NotaFiscal>.Failure(Errors.InvoiceNotFound);
        }

        var items = await LoadItemsAsync([id], timeoutToken).ConfigureAwait(false);
        return Restore(row, items);
    }, cancellationToken);

    public Task<Result<IReadOnlyList<NotaFiscal>>> ListAsync(
        long? beforeNumero,
        int take,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        // LINQ 2: keyset pagination by the immutable, unique sequence number.
        var query = _dbContext.NotasFiscais.AsNoTracking();
        if (beforeNumero.HasValue)
        {
            query = query.Where(nota => nota.Numero < beforeNumero.Value);
        }

        var rows = await query
            .OrderByDescending(nota => nota.Numero)
            .Take(take)
            .ToArrayAsync(timeoutToken)
            .ConfigureAwait(false);
        if (rows.Length == 0)
        {
            return Result<IReadOnlyList<NotaFiscal>>.Success([]);
        }

        // LINQ 3: one set-based item query for the whole page; this avoids N+1.
        var itemRows = await LoadItemsAsync(
            rows.Select(nota => nota.Id).ToArray(),
            timeoutToken).ConfigureAwait(false);
        var byInvoice = itemRows.ToLookup(item => item.NotaFiscalId);

        var invoices = new List<NotaFiscal>(rows.Length);
        foreach (var row in rows)
        {
            var restored = Restore(row, byInvoice[row.Id]);
            if (restored.IsFailure)
            {
                return Result<IReadOnlyList<NotaFiscal>>.Failure(restored.Error);
            }

            invoices.Add(restored.Value!);
        }

        return Result<IReadOnlyList<NotaFiscal>>.Success(invoices);
    }, cancellationToken);

    public Task<Result<NotaFiscal>> ReplaceItemsAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset now,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(timeoutToken).ConfigureAwait(false);

        var row = await _dbContext.NotasFiscais
            .FromSqlInterpolated($"""SELECT id, numero, status, created_at, updated_at, fechada_at FROM notas_fiscais WHERE id = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(timeoutToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.InvoiceNotFound);
        }

        if (!string.Equals(row.Status, "ABERTA", StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.InvoiceClosedImmutable);
        }

        if (await HasActivePrintClaimAsync(id, timeoutToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.InvoicePrintInProgress);
        }

        await _dbContext.ItensNotaFiscal
            .Where(item => item.NotaFiscalId == id)
            .ExecuteDeleteAsync(timeoutToken)
            .ConfigureAwait(false);
        var itemRows = itens.Select(ToRecord).ToArray();
        _dbContext.ItensNotaFiscal.AddRange(itemRows);
        row.UpdatedAt = now;
        await _dbContext.SaveChangesAsync(timeoutToken).ConfigureAwait(false);
        await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
        return Restore(row, itemRows);
    }, cancellationToken);

    public Task<Result> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(timeoutToken).ConfigureAwait(false);
        var row = await _dbContext.NotasFiscais
            .FromSqlInterpolated($"""SELECT id, numero, status, created_at, updated_at, fechada_at FROM notas_fiscais WHERE id = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(timeoutToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result.Failure(Errors.InvoiceNotFound);
        }

        if (!string.Equals(row.Status, "ABERTA", StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result.Failure(Errors.InvoiceClosedImmutable);
        }

        if (await HasActivePrintClaimAsync(id, timeoutToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result.Failure(Errors.InvoicePrintInProgress);
        }

        await _dbContext.ItensNotaFiscal
            .Where(item => item.NotaFiscalId == id)
            .ExecuteDeleteAsync(timeoutToken)
            .ConfigureAwait(false);
        _dbContext.NotasFiscais.Remove(row);
        await _dbContext.SaveChangesAsync(timeoutToken).ConfigureAwait(false);
        await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
        return Result.Success();
    }, cancellationToken);

    private async Task<ItemNotaRecord[]> LoadItemsAsync(
        IReadOnlyCollection<Guid> invoiceIds,
        CancellationToken cancellationToken) =>
        await _dbContext.ItensNotaFiscal
            .AsNoTracking()
            .Where(item => invoiceIds.Contains(item.NotaFiscalId))
            .OrderBy(item => item.NotaFiscalId)
            .ThenBy(item => item.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

    private Task<bool> HasActivePrintClaimAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        return _dbContext.IdempotencyKeys
            .AsNoTracking()
            .AnyAsync(key =>
                key.Scope == ImprimirNotaUseCase.IdempotencyScope &&
                key.ResourceId == id &&
                key.Status == "PROCESSING",
                cancellationToken);
    }

    private static ItemNotaRecord ToRecord(ItemNota item) => new()
    {
        Id = item.Id,
        NotaFiscalId = item.NotaFiscalId,
        ProdutoId = item.ProdutoId,
        ProdutoCodigo = item.ProdutoCodigo,
        ProdutoDescricao = item.ProdutoDescricao,
        Quantidade = item.Quantidade,
        CreatedAt = item.CreatedAt,
    };

    private static Result<NotaFiscal> Restore(
        NotaFiscalRecord row,
        IEnumerable<ItemNotaRecord> itemRows)
    {
        if (!StatusNFStorage.TryParse(row.Status, out var status))
        {
            return Result<NotaFiscal>.Failure(Errors.PersistenceInvariantViolation);
        }

        var items = new List<ItemNota>();
        foreach (var itemRow in itemRows)
        {
            var item = ItemNota.Restore(
                itemRow.Id,
                itemRow.NotaFiscalId,
                itemRow.ProdutoId,
                itemRow.ProdutoCodigo,
                itemRow.ProdutoDescricao,
                itemRow.Quantidade,
                itemRow.CreatedAt);
            if (item.IsFailure)
            {
                return Result<NotaFiscal>.Failure(Errors.PersistenceInvariantViolation);
            }

            items.Add(item.Value!);
        }

        var invoice = NotaFiscal.Restore(
            row.Id,
            row.Numero,
            status,
            items,
            row.CreatedAt,
            row.UpdatedAt,
            row.FechadaAt);
        return invoice.IsSuccess
            ? invoice
            : Result<NotaFiscal>.Failure(Errors.PersistenceInvariantViolation);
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
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException)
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
    }

    private static async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task<Result>> operation,
        CancellationToken cancellationToken)
    {
        var wrapped = await ExecuteAsync(async token =>
        {
            var result = await operation(token).ConfigureAwait(false);
            return result.IsSuccess
                ? Result<bool>.Success(true)
                : Result<bool>.Failure(result.Error);
        }, cancellationToken).ConfigureAwait(false);
        return wrapped.IsSuccess ? Result.Success() : Result.Failure(wrapped.Error);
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
}
