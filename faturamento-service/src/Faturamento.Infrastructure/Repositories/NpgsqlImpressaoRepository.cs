using System.Data;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

/// <summary>
/// Repositório especializado para controle de concorrência e idempotência atômica de 2 fases.
/// Utiliza ADO.NET (Npgsql) direto para controle fino de locks (FOR UPDATE), tratamento de estados
/// de concorrência PostgreSQL (55P03, 40001, 40P01) e alta performance sem overhead do Change Tracker do EF.
/// </summary>
public sealed class NpgsqlImpressaoRepository : IImpressaoRepository
{
    private const int QueryTimeoutSeconds = 5;
    private const string ProcessingStatus = "PROCESSING";
    private const string CompletedStatus = "COMPLETED";
    private const string FailedStatus = "FAILED";
    private const string ProcessingResourceIndex =
        "ux_idempotency_keys_processing_resource";
    private const string LockNotAvailableSqlState = "55P03";
    private const string SerializationFailureSqlState = "40001";
    private const string DeadlockDetectedSqlState = "40P01";

    private readonly DatabaseManager _database;

    public NpgsqlImpressaoRepository(DatabaseManager database)
    {
        _database = database;
    }

    public Task<Result<ImpressaoClaim>> TryClaimAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        await using var connection =
            await _database.OpenConnectionAsync(timeoutToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            timeoutToken).ConfigureAwait(false);

        var invoiceRow = await LoadInvoiceForUpdateAsync(
            connection,
            transaction,
            notaFiscalId,
            timeoutToken).ConfigureAwait(false);
        if (invoiceRow.IsFailure)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(invoiceRow.Error);
        }

        await DeleteExpiredIdempotencyAsync(
            connection,
            transaction,
            scope,
            idempotencyKey,
            timeoutToken).ConfigureAwait(false);

        var idempotency = await LoadIdempotencyForUpdateAsync(
            connection,
            transaction,
            scope,
            idempotencyKey,
            timeoutToken).ConfigureAwait(false);
        if (idempotency is not null)
        {
            if (!string.Equals(idempotency.RequestHash, requestHash, StringComparison.Ordinal) ||
                idempotency.ResourceId != notaFiscalId)
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<ImpressaoClaim>.Failure(Errors.IdempotencyConflict);
            }

            if (string.Equals(idempotency.Status, CompletedStatus, StringComparison.Ordinal))
            {
                var replayedInvoice = await LoadInvoiceWithItemsAsync(
                    connection,
                    transaction,
                    invoiceRow.Value!,
                    timeoutToken).ConfigureAwait(false);
                if (replayedInvoice.IsFailure || replayedInvoice.Value!.Status != StatusNF.Fechada)
                {
                    await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                    return Result<ImpressaoClaim>.Failure(Errors.PersistenceInvariantViolation);
                }

                await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
                return Result<ImpressaoClaim>.Success(
                    new ImpressaoClaim(replayedInvoice.Value, Replayed: true));
            }

            if (string.Equals(idempotency.Status, ProcessingStatus, StringComparison.Ordinal) &&
                idempotency.LeaseIsActive)
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<ImpressaoClaim>.Failure(Errors.IdempotencyInProgress);
            }

            if (!string.Equals(idempotency.Status, FailedStatus, StringComparison.Ordinal) &&
                !string.Equals(idempotency.Status, ProcessingStatus, StringComparison.Ordinal))
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<ImpressaoClaim>.Failure(Errors.PersistenceInvariantViolation);
            }
        }

        if (!StatusNFStorage.TryParse(invoiceRow.Value!.Status, out var invoiceStatus))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(Errors.PersistenceInvariantViolation);
        }

        if (invoiceStatus != StatusNF.Aberta)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(Errors.InvoiceNotOpen);
        }

        var invoice = await LoadInvoiceWithItemsAsync(
            connection,
            transaction,
            invoiceRow.Value,
            timeoutToken).ConfigureAwait(false);
        if (invoice.IsFailure)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(invoice.Error);
        }

        var printable = invoice.Value!.ValidateForPrinting();
        if (printable.IsFailure)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(printable.Error);
        }

        await ExpireStaleClaimsAsync(
            connection,
            transaction,
            notaFiscalId,
            scope,
            timeoutToken).ConfigureAwait(false);

        if (await HasActiveClaimAsync(
                connection,
                transaction,
                notaFiscalId,
                scope,
                idempotencyKey,
                timeoutToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(Errors.IdempotencyInProgress);
        }

        var claimed = await UpsertClaimAsync(
            connection,
            transaction,
            notaFiscalId,
            scope,
            idempotencyKey,
            requestHash,
            timeoutToken).ConfigureAwait(false);
        if (!claimed)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<ImpressaoClaim>.Failure(Errors.IdempotencyConflict);
        }

        await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
        return Result<ImpressaoClaim>.Success(new ImpressaoClaim(invoice.Value, Replayed: false));
    }, cancellationToken);

    public Task<Result<NotaFiscal>> CompleteAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        await using var connection =
            await _database.OpenConnectionAsync(timeoutToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            timeoutToken).ConfigureAwait(false);

        var invoiceRow = await LoadInvoiceForUpdateAsync(
            connection,
            transaction,
            notaFiscalId,
            timeoutToken).ConfigureAwait(false);
        if (invoiceRow.IsFailure)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(invoiceRow.Error);
        }

        var idempotency = await LoadIdempotencyForUpdateAsync(
            connection,
            transaction,
            scope,
            idempotencyKey,
            timeoutToken).ConfigureAwait(false);
        if (idempotency is null)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.IdempotencyClaimLost);
        }

        if (!string.Equals(idempotency.RequestHash, requestHash, StringComparison.Ordinal) ||
            idempotency.ResourceId != notaFiscalId)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.IdempotencyConflict);
        }

        if (string.Equals(idempotency.Status, CompletedStatus, StringComparison.Ordinal))
        {
            var replayed = await LoadInvoiceWithItemsAsync(
                connection,
                transaction,
                invoiceRow.Value!,
                timeoutToken).ConfigureAwait(false);
            if (replayed.IsFailure || replayed.Value!.Status != StatusNF.Fechada)
            {
                await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
                return Result<NotaFiscal>.Failure(Errors.PersistenceInvariantViolation);
            }

            await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
            return replayed;
        }

        if (!string.Equals(idempotency.Status, ProcessingStatus, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.IdempotencyClaimLost);
        }

        if (!StatusNFStorage.TryParse(invoiceRow.Value!.Status, out var currentStatus))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.PersistenceInvariantViolation);
        }

        if (currentStatus != StatusNF.Aberta)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.ConcurrentInvoiceChange);
        }

        var items = await LoadItemsAsync(
            connection,
            transaction,
            notaFiscalId,
            timeoutToken).ConfigureAwait(false);
        if (items.IsFailure)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(items.Error);
        }

        var closedRow = await CloseInvoiceAsync(
            connection,
            transaction,
            notaFiscalId,
            timeoutToken).ConfigureAwait(false);
        if (closedRow is null)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.ConcurrentInvoiceChange);
        }

        var closedInvoice = RestoreInvoice(closedRow, items.Value!);
        if (closedInvoice.IsFailure)
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return closedInvoice;
        }

        if (!await CompleteClaimAsync(
                connection,
                transaction,
                closedInvoice.Value!,
                scope,
                idempotencyKey,
                requestHash,
                timeoutToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(timeoutToken).ConfigureAwait(false);
            return Result<NotaFiscal>.Failure(Errors.IdempotencyClaimLost);
        }

        await transaction.CommitAsync(timeoutToken).ConfigureAwait(false);
        return closedInvoice;
    }, cancellationToken);

    public Task<Result> FailAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        Error reason,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'FAILED',
                response_status = $5,
                response_headers = jsonb_build_object(
                    'Content-Type', 'application/problem+json'),
                response_body = jsonb_build_object(
                    'errorCode', $6::text,
                    'message', $7::text),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND idempotency_key = $2
              AND request_hash = $3
              AND resource_id = $4
              AND status = 'PROCESSING';
            """;

        await using var connection =
            await _database.OpenConnectionAsync(timeoutToken).ConfigureAwait(false);
        await using var command = CreateCommand(sql, connection);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        AddParameter(command, NpgsqlDbType.Varchar, requestHash);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        AddParameter(command, NpgsqlDbType.Smallint, GetResponseStatus(reason.Type));
        AddParameter(command, NpgsqlDbType.Text, reason.Code);
        AddParameter(command, NpgsqlDbType.Text, reason.Message);

        var affected = await command.ExecuteNonQueryAsync(timeoutToken).ConfigureAwait(false);
        return affected == 1
            ? Result.Success()
            : Result.Failure(Errors.IdempotencyClaimLost);
    }, cancellationToken);

    public Task<Result> MakeClaimRetryableAsync(
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken) => ExecuteAsync(async timeoutToken =>
    {
        const string sql = """
            UPDATE idempotency_keys
            SET locked_until = clock_timestamp(),
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND idempotency_key = $2
              AND request_hash = $3
              AND resource_id = $4
              AND status = 'PROCESSING';
            """;

        await using var connection =
            await _database.OpenConnectionAsync(timeoutToken).ConfigureAwait(false);
        await using var command = CreateCommand(sql, connection);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        AddParameter(command, NpgsqlDbType.Varchar, requestHash);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);

        var affected = await command.ExecuteNonQueryAsync(timeoutToken).ConfigureAwait(false);
        return affected == 1
            ? Result.Success()
            : Result.Failure(Errors.IdempotencyClaimLost);
    }, cancellationToken);

    private static async Task<Result<InvoiceRow>> LoadInvoiceForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid notaFiscalId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, numero, status, created_at, updated_at, fechada_at
            FROM notas_fiscais
            WHERE id = $1
            FOR UPDATE;
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Result<InvoiceRow>.Success(MapInvoiceRow(reader))
            : Result<InvoiceRow>.Failure(Errors.InvoiceNotFound);
    }

    private static async Task<IdempotencyRow?> LoadIdempotencyForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string scope,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT request_hash,
                   status,
                   resource_id,
                   COALESCE(
                       locked_until,
                       updated_at + INTERVAL '30 seconds'
                   ) > clock_timestamp() AS lease_is_active
            FROM idempotency_keys
            WHERE scope = $1
              AND idempotency_key = $2
            FOR UPDATE;
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new IdempotencyRow(
            reader.GetString(reader.GetOrdinal("request_hash")),
            reader.GetString(reader.GetOrdinal("status")),
            reader.IsDBNull(reader.GetOrdinal("resource_id"))
                ? null
                : reader.GetGuid(reader.GetOrdinal("resource_id")),
            reader.GetBoolean(reader.GetOrdinal("lease_is_active")));
    }

    private static async Task DeleteExpiredIdempotencyAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string scope,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        const string sql = """
            DELETE FROM idempotency_keys
            WHERE scope = $1
              AND idempotency_key = $2
              AND expires_at <= clock_timestamp();
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<NotaFiscal>> LoadInvoiceWithItemsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        InvoiceRow invoice,
        CancellationToken cancellationToken)
    {
        var items = await LoadItemsAsync(
            connection,
            transaction,
            invoice.Id,
            cancellationToken).ConfigureAwait(false);
        return items.IsSuccess
            ? RestoreInvoice(invoice, items.Value!)
            : Result<NotaFiscal>.Failure(items.Error);
    }

    private static async Task<Result<IReadOnlyList<ItemNota>>> LoadItemsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid notaFiscalId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id,
                   nota_fiscal_id,
                   produto_id,
                   produto_codigo,
                   produto_descricao,
                   quantidade,
                   created_at
            FROM itens_nota_fiscal
            WHERE nota_fiscal_id = $1
            ORDER BY id;
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        var items = new List<ItemNota>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = ItemNota.Restore(
                reader.GetGuid(reader.GetOrdinal("id")),
                reader.GetGuid(reader.GetOrdinal("nota_fiscal_id")),
                reader.GetGuid(reader.GetOrdinal("produto_id")),
                reader.GetString(reader.GetOrdinal("produto_codigo")),
                reader.GetString(reader.GetOrdinal("produto_descricao")),
                reader.GetInt32(reader.GetOrdinal("quantidade")),
                reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("created_at")));
            if (item.IsFailure)
            {
                return Result<IReadOnlyList<ItemNota>>.Failure(
                    Errors.PersistenceInvariantViolation);
            }

            items.Add(item.Value!);
        }

        return Result<IReadOnlyList<ItemNota>>.Success(items);
    }

    private static async Task ExpireStaleClaimsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid notaFiscalId,
        string scope,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'FAILED',
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND resource_id = $2
              AND status = 'PROCESSING'
              AND COALESCE(
                    locked_until,
                    updated_at + INTERVAL '30 seconds'
                  ) <= clock_timestamp();
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> HasActiveClaimAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1
                FROM idempotency_keys
                WHERE scope = $1
                  AND resource_id = $2
                  AND idempotency_key <> $3
                  AND status = 'PROCESSING'
            );
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    private static async Task<bool> UpsertClaimAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid notaFiscalId,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken)
    {
        const string sql = """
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
                $1,
                $2,
                $3,
                'PROCESSING',
                $4,
                clock_timestamp() + INTERVAL '30 seconds',
                clock_timestamp() + INTERVAL '24 hours'
            )
            ON CONFLICT (scope, idempotency_key)
            DO UPDATE
            SET status = 'PROCESSING',
                response_status = NULL,
                response_headers = NULL,
                response_body = NULL,
                resource_id = EXCLUDED.resource_id,
                locked_until = EXCLUDED.locked_until,
                updated_at = clock_timestamp(),
                expires_at = GREATEST(
                    idempotency_keys.expires_at,
                    EXCLUDED.expires_at
                )
            WHERE idempotency_keys.request_hash = EXCLUDED.request_hash
              AND idempotency_keys.resource_id = EXCLUDED.resource_id
              AND idempotency_keys.status = 'FAILED'
            RETURNING idempotency_key;
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        AddParameter(command, NpgsqlDbType.Varchar, requestHash);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string;
    }

    private static async Task<InvoiceRow?> CloseInvoiceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid notaFiscalId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE notas_fiscais
            SET status = 'FECHADA',
                fechada_at = clock_timestamp(),
                updated_at = clock_timestamp()
            WHERE id = $1
              AND status = 'ABERTA'
            RETURNING id, numero, status, created_at, updated_at, fechada_at;
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Uuid, notaFiscalId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? MapInvoiceRow(reader)
            : null;
    }

    private static async Task<bool> CompleteClaimAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        NotaFiscal invoice,
        string scope,
        string idempotencyKey,
        string requestHash,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'COMPLETED',
                response_status = 200,
                response_headers = jsonb_build_object(
                    'Content-Type', 'application/json'),
                response_body = jsonb_build_object(
                    'id', $5::uuid,
                    'numero', $6::bigint,
                    'status', 'FECHADA',
                    'fechadaAt', $7::timestamptz),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND idempotency_key = $2
              AND request_hash = $3
              AND resource_id = $4
              AND status = 'PROCESSING';
            """;

        await using var command = CreateCommand(sql, connection, transaction);
        AddParameter(command, NpgsqlDbType.Varchar, scope);
        AddParameter(command, NpgsqlDbType.Varchar, idempotencyKey);
        AddParameter(command, NpgsqlDbType.Varchar, requestHash);
        AddParameter(command, NpgsqlDbType.Uuid, invoice.Id);
        AddParameter(command, NpgsqlDbType.Uuid, invoice.Id);
        AddParameter(command, NpgsqlDbType.Bigint, invoice.Numero);
        AddParameter(command, NpgsqlDbType.TimestampTz, invoice.FechadaAt!.Value);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static Result<NotaFiscal> RestoreInvoice(
        InvoiceRow row,
        IReadOnlyList<ItemNota> items)
    {
        if (!StatusNFStorage.TryParse(row.Status, out var status))
        {
            return Result<NotaFiscal>.Failure(Errors.PersistenceInvariantViolation);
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

    private static InvoiceRow MapInvoiceRow(NpgsqlDataReader reader) => new(
        reader.GetGuid(reader.GetOrdinal("id")),
        reader.GetInt64(reader.GetOrdinal("numero")),
        reader.GetString(reader.GetOrdinal("status")),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("created_at")),
        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("updated_at")),
        reader.IsDBNull(reader.GetOrdinal("fechada_at"))
            ? null
            : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("fechada_at")));

    private static NpgsqlCommand CreateCommand(
        string sql,
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction = null) =>
        new(sql, connection, transaction)
        {
            CommandTimeout = QueryTimeoutSeconds,
        };

    private static void AddParameter(NpgsqlCommand command, NpgsqlDbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.NpgsqlDbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static short GetResponseStatus(ErrorType type) => type switch
    {
        ErrorType.Validation => 400,
        ErrorType.NotFound => 404,
        ErrorType.Conflict => 409,
        ErrorType.InsufficientStock => 422,
        ErrorType.DependencyUnavailable or ErrorType.DependencyTimeout => 503,
        ErrorType.Cancelled => 408,
        _ => 500,
    };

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
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                exception.ConstraintName,
                ProcessingResourceIndex,
                StringComparison.Ordinal))
        {
            return Result<T>.Failure(Errors.IdempotencyInProgress);
        }
        catch (PostgresException exception) when (
            exception.SqlState is LockNotAvailableSqlState or
                SerializationFailureSqlState or
                DeadlockDetectedSqlState)
        {
            return Result<T>.Failure(Errors.ConcurrentInvoiceChange);
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            return Result<T>.Failure(
                cancellationToken.IsCancellationRequested
                    ? Errors.RequestCancelled
                    : Errors.DatabaseTimeout);
        }
        catch (PostgresException)
        {
            return Result<T>.Failure(Errors.PersistenceInvariantViolation);
        }
        catch (TimeoutException)
        {
            return Result<T>.Failure(Errors.DatabaseTimeout);
        }
        catch (NpgsqlException) when (cancellationToken.IsCancellationRequested)
        {
            return Result<T>.Failure(Errors.RequestCancelled);
        }
        catch (NpgsqlException exception) when (ContainsTimeout(exception))
        {
            return Result<T>.Failure(Errors.DatabaseTimeout);
        }
        catch (NpgsqlException)
        {
            return Result<T>.Failure(Errors.DatabaseUnavailable);
        }
        catch (Exception)
        {
            return Result<T>.Failure(Errors.PersistenceInvariantViolation);
        }
    }

    private static async Task<Result> ExecuteAsync(
        Func<CancellationToken, Task<Result>> operation,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteAsync(async token =>
        {
            var nonGeneric = await operation(token).ConfigureAwait(false);
            return nonGeneric.IsSuccess
                ? Result<bool>.Success(true)
                : Result<bool>.Failure(nonGeneric.Error);
        }, cancellationToken).ConfigureAwait(false);

        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error);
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

    private sealed record InvoiceRow(
        Guid Id,
        long Numero,
        string Status,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        DateTimeOffset? FechadaAt);

    private sealed record IdempotencyRow(
        string RequestHash,
        string Status,
        Guid? ResourceId,
        bool LeaseIsActive);
}
