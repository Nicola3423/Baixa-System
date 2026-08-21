using System.Security.Cryptography;
using System.Text;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class ImpressaoRepositoryIntegrationTests
{
    [PostgresFact]
    public async Task CompletedClaim_IsReplayedWithoutCreatingAnotherClaim()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var invoiceId = Guid.NewGuid();
        var key = $"integration-replay-{Guid.NewGuid():N}";
        var hash = RequestHash(invoiceId);
        await SeedOpenInvoiceAsync(connectionString, invoiceId);

        try
        {
            await using var manager = DatabaseManager.Create(connectionString);
            var repository = new NpgsqlImpressaoRepository(manager);

            var claimed = await repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);
            var completed = await repository.CompleteAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);
            var replayed = await repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);

            Assert.True(claimed.IsSuccess);
            Assert.False(claimed.Value!.Replayed);
            Assert.True(completed.IsSuccess);
            Assert.Equal(StatusNF.Fechada, completed.Value!.Status);
            Assert.True(replayed.IsSuccess);
            Assert.True(replayed.Value!.Replayed);
            Assert.Equal(StatusNF.Fechada, replayed.Value.NotaFiscal.Status);
        }
        finally
        {
            await CleanupInvoiceAsync(connectionString, invoiceId);
        }
    }

    [PostgresFact]
    public async Task ConfirmedStockRejection_ReleasesClaimAndKeepsInvoiceOpen()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var invoiceId = Guid.NewGuid();
        var key = $"integration-failure-{Guid.NewGuid():N}";
        var hash = RequestHash(invoiceId);
        await SeedOpenInvoiceAsync(connectionString, invoiceId);

        try
        {
            await using var manager = DatabaseManager.Create(connectionString);
            var repository = new NpgsqlImpressaoRepository(manager);

            var claimed = await repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);
            var failed = await repository.FailAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                Errors.InsufficientStock,
                CancellationToken.None);
            var state = await ReadStateAsync(connectionString, invoiceId, key);

            Assert.True(claimed.IsSuccess);
            Assert.True(failed.IsSuccess);
            Assert.Equal("ABERTA", state.InvoiceStatus);
            Assert.Null(state.ClosedAt);
            Assert.Equal("FAILED", state.IdempotencyStatus);
            Assert.Equal((short)422, state.ResponseStatus);

            var reclaimed = await repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);
            Assert.True(reclaimed.IsSuccess);
            Assert.False(reclaimed.Value!.Replayed);
        }
        finally
        {
            await CleanupInvoiceAsync(connectionString, invoiceId);
        }
    }

    [PostgresFact]
    public async Task RemoteCommitWithLostResponse_BlocksMutationsUntilReplayClosesInvoice()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var invoiceId = Guid.NewGuid();
        var key = $"integration-ambiguous-{Guid.NewGuid():N}";
        await SeedOpenInvoiceAsync(connectionString, invoiceId);

        try
        {
            await using var manager = DatabaseManager.Create(connectionString);
            var printRepository = new NpgsqlImpressaoRepository(manager);
            var stock = new CommitThenLoseResponseEstoqueClient();
            var useCase = new ImprimirNotaUseCase(printRepository, stock);

            var firstAttempt = await useCase.ExecuteAsync(
                invoiceId,
                key,
                "integration-ambiguous-first",
                "Bearer integration-token",
                CancellationToken.None);
            var ambiguousState = await ReadStateAsync(connectionString, invoiceId, key);

            Assert.True(firstAttempt.IsFailure);
            Assert.Equal(Errors.StockTimeout, firstAttempt.Error);
            Assert.Equal(1, stock.DebitCommitCount);
            Assert.Equal("ABERTA", ambiguousState.InvoiceStatus);
            Assert.Equal("PROCESSING", ambiguousState.IdempotencyStatus);
            Assert.False(ambiguousState.LeaseIsActive);

            var replacement = ItemNota.Restore(
                Guid.NewGuid(),
                invoiceId,
                Guid.NewGuid(),
                "MUST-NOT-REPLACE",
                "Mutação bloqueada durante reconciliação",
                1,
                DateTimeOffset.UtcNow).Value!;
            await using (var context = CreateContext(manager))
            {
                var invoiceRepository = new EfNotaRepository(context);
                var update = await invoiceRepository.ReplaceItemsAsync(
                    invoiceId,
                    [replacement],
                    DateTimeOffset.UtcNow,
                    CancellationToken.None);

                Assert.True(update.IsFailure);
                Assert.Equal(Errors.InvoicePrintInProgress, update.Error);
            }

            await using (var context = CreateContext(manager))
            {
                var invoiceRepository = new EfNotaRepository(context);
                var delete = await invoiceRepository.DeleteAsync(
                    invoiceId,
                    CancellationToken.None);

                Assert.True(delete.IsFailure);
                Assert.Equal(Errors.InvoicePrintInProgress, delete.Error);
            }

            var replay = await useCase.ExecuteAsync(
                invoiceId,
                key,
                "integration-ambiguous-replay",
                "Bearer integration-token",
                CancellationToken.None);
            var reconciledState = await ReadStateAsync(connectionString, invoiceId, key);

            Assert.True(replay.IsSuccess);
            Assert.Equal(StatusNF.Fechada, replay.Value!.Status);
            Assert.Equal(1, stock.DebitCommitCount);
            Assert.Equal(1, stock.ReplayCount);
            Assert.Equal("FECHADA", reconciledState.InvoiceStatus);
            Assert.Equal("COMPLETED", reconciledState.IdempotencyStatus);
            Assert.False(reconciledState.LeaseIsActive);
        }
        finally
        {
            await CleanupInvoiceAsync(connectionString, invoiceId);
        }
    }

    [PostgresFact]
    public async Task DifferentKeys_AllowOnlyOneActiveClaimPerInvoice()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var invoiceId = Guid.NewGuid();
        var firstKey = $"integration-first-{Guid.NewGuid():N}";
        var secondKey = $"integration-second-{Guid.NewGuid():N}";
        var hash = RequestHash(invoiceId);
        await SeedOpenInvoiceAsync(connectionString, invoiceId);

        try
        {
            await using var manager = DatabaseManager.Create(connectionString);
            var repository = new NpgsqlImpressaoRepository(manager);

            var firstTask = repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                firstKey,
                hash,
                CancellationToken.None);
            var secondTask = repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                secondKey,
                hash,
                CancellationToken.None);
            var results = await Task.WhenAll(firstTask, secondTask);

            Assert.Single(results, result => result.IsSuccess);
            var rejected = Assert.Single(results, result => result.IsFailure);
            Assert.Equal(Errors.IdempotencyInProgress, rejected.Error);

            var winnerKey = results[0].IsSuccess ? firstKey : secondKey;
            var madeRetryable = await repository.MakeClaimRetryableAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                winnerKey,
                hash,
                CancellationToken.None);
            Assert.True(madeRetryable.IsSuccess);
        }
        finally
        {
            await CleanupInvoiceAsync(connectionString, invoiceId);
        }
    }

    [PostgresFact]
    public async Task Complete_AtomicallyClosesInvoiceAndStoresResponse()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var invoiceId = Guid.NewGuid();
        var key = $"integration-complete-{Guid.NewGuid():N}";
        var hash = RequestHash(invoiceId);
        await SeedOpenInvoiceAsync(connectionString, invoiceId);

        try
        {
            await using var manager = DatabaseManager.Create(connectionString);
            var repository = new NpgsqlImpressaoRepository(manager);
            var claimed = await repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);

            var completed = await repository.CompleteAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                hash,
                CancellationToken.None);
            var state = await ReadStateAsync(connectionString, invoiceId, key);

            Assert.True(claimed.IsSuccess);
            Assert.True(completed.IsSuccess);
            Assert.Equal("FECHADA", state.InvoiceStatus);
            Assert.NotNull(state.ClosedAt);
            Assert.Equal("COMPLETED", state.IdempotencyStatus);
            Assert.Equal((short)200, state.ResponseStatus);
            Assert.True(state.HasResponseBody);
        }
        finally
        {
            await CleanupInvoiceAsync(connectionString, invoiceId);
        }
    }

    [PostgresFact]
    public async Task DatabaseManager_UsesNeonPoolLimitWithoutStartupIo()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();

        await using var manager = DatabaseManager.Create(connectionString);
        var configured = new NpgsqlConnectionStringBuilder(manager.DataSource.ConnectionString);

        Assert.Equal(5, DatabaseManager.MaximumPoolSize);
        Assert.Equal(5, configured.MaxPoolSize);
        Assert.Equal(5, configured.CommandTimeout);
        Assert.Equal("faturamento-service", configured.ApplicationName);
        Assert.True(await manager.IsHealthyAsync(CancellationToken.None));
    }

    [PostgresFact]
    public async Task ExpiredIdempotencyKey_CanBeReusedAfterTwentyFourHours()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var invoiceId = Guid.NewGuid();
        var key = $"integration-expired-{Guid.NewGuid():N}";
        await SeedOpenInvoiceAsync(connectionString, invoiceId);
        await SeedExpiredIdempotencyAsync(connectionString, invoiceId, key);

        try
        {
            await using var manager = DatabaseManager.Create(connectionString);
            var repository = new NpgsqlImpressaoRepository(manager);
            var claimed = await repository.TryClaimAsync(
                invoiceId,
                ImprimirNotaUseCase.IdempotencyScope,
                key,
                RequestHash(invoiceId),
                CancellationToken.None);

            Assert.True(claimed.IsSuccess);
            Assert.False(claimed.Value!.Replayed);
        }
        finally
        {
            await CleanupInvoiceAsync(connectionString, invoiceId);
        }
    }

    private static async Task SeedOpenInvoiceAsync(string connectionString, Guid invoiceId)
    {
        const string invoiceSql = """
            INSERT INTO notas_fiscais (id, status)
            VALUES ($1, 'ABERTA');
            """;
        const string itemSql = """
            INSERT INTO itens_nota_fiscal (
                id,
                nota_fiscal_id,
                produto_id,
                produto_codigo,
                produto_descricao,
                quantidade
            )
            VALUES ($1, $2, $3, 'INTEGRATION-SKU', 'Produto de integração', 2);
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var invoice = new NpgsqlCommand(invoiceSql, connection, transaction))
        {
            Add(invoice, NpgsqlDbType.Uuid, invoiceId);
            await invoice.ExecuteNonQueryAsync();
        }

        await using (var item = new NpgsqlCommand(itemSql, connection, transaction))
        {
            Add(item, NpgsqlDbType.Uuid, Guid.NewGuid());
            Add(item, NpgsqlDbType.Uuid, invoiceId);
            Add(item, NpgsqlDbType.Uuid, Guid.NewGuid());
            await item.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static async Task SeedExpiredIdempotencyAsync(
        string connectionString,
        Guid invoiceId,
        string key)
    {
        const string sql = """
            INSERT INTO idempotency_keys (
                scope,
                idempotency_key,
                request_hash,
                status,
                resource_id,
                created_at,
                updated_at,
                expires_at
            ) VALUES (
                $1,
                $2,
                repeat('a', 64),
                'FAILED',
                $3,
                clock_timestamp() - INTERVAL '48 hours',
                clock_timestamp() - INTERVAL '25 hours',
                clock_timestamp() - INTERVAL '24 hours'
            );
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        Add(command, NpgsqlDbType.Varchar, ImprimirNotaUseCase.IdempotencyScope);
        Add(command, NpgsqlDbType.Varchar, key);
        Add(command, NpgsqlDbType.Uuid, invoiceId);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<PersistedState> ReadStateAsync(
        string connectionString,
        Guid invoiceId,
        string key)
    {
        const string sql = """
            SELECT nf.status,
                   nf.fechada_at,
                   ik.status,
                   ik.response_status,
                   ik.response_body IS NOT NULL,
                   ik.status = 'PROCESSING'
                   AND COALESCE(
                           ik.locked_until,
                           ik.updated_at + INTERVAL '30 seconds'
                       ) > clock_timestamp()
            FROM notas_fiscais AS nf
            JOIN idempotency_keys AS ik
              ON ik.resource_id = nf.id
             AND ik.scope = $2
             AND ik.idempotency_key = $3
            WHERE nf.id = $1;
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        Add(command, NpgsqlDbType.Uuid, invoiceId);
        Add(command, NpgsqlDbType.Varchar, ImprimirNotaUseCase.IdempotencyScope);
        Add(command, NpgsqlDbType.Varchar, key);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new PersistedState(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt16(3),
            reader.GetBoolean(4),
            reader.GetBoolean(5));
    }

    private static async Task CleanupInvoiceAsync(string connectionString, Guid invoiceId)
    {
        string[] statements =
        [
            "DELETE FROM idempotency_keys WHERE resource_id = $1;",
            "DELETE FROM itens_nota_fiscal WHERE nota_fiscal_id = $1;",
            "DELETE FROM notas_fiscais WHERE id = $1;",
        ];

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var statement in statements)
        {
            await using var command = new NpgsqlCommand(statement, connection, transaction);
            Add(command, NpgsqlDbType.Uuid, invoiceId);
            await command.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static string RequestHash(Guid invoiceId)
    {
        var canonical = $"POST\n/notas/{invoiceId:D}/imprimir";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    private static void Add(NpgsqlCommand command, NpgsqlDbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.NpgsqlDbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static FaturamentoDbContext CreateContext(DatabaseManager manager)
    {
        var options = new DbContextOptionsBuilder<FaturamentoDbContext>()
            .UseNpgsql(manager.DataSource, npgsql => npgsql.CommandTimeout(5))
            .Options;
        return new FaturamentoDbContext(options);
    }

    private sealed record PersistedState(
        string InvoiceStatus,
        DateTimeOffset? ClosedAt,
        string IdempotencyStatus,
        short? ResponseStatus,
        bool HasResponseBody,
        bool LeaseIsActive);

    private sealed class CommitThenLoseResponseEstoqueClient : IEstoqueClient
    {
        private BaixaEstoqueRequest? _committedRequest;

        public int DebitCommitCount { get; private set; }

        public int ReplayCount { get; private set; }

        public Task<Result<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
            IReadOnlyCollection<Guid> produtoIds,
            string correlationId,
            string? authorization,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result<IReadOnlyList<ProdutoSnapshot>>.Success([]));

        public Task<Result> BaixarAsync(
            BaixaEstoqueRequest request,
            string correlationId,
            string? authorization,
            CancellationToken cancellationToken)
        {
            if (_committedRequest is null)
            {
                _committedRequest = request;
                DebitCommitCount++;
                return Task.FromResult(Result.Failure(Errors.StockTimeout));
            }

            var sameOperation =
                request.NotaFiscalId == _committedRequest.NotaFiscalId &&
                request.IdempotencyKey == _committedRequest.IdempotencyKey &&
                request.Itens.SequenceEqual(_committedRequest.Itens);
            if (!sameOperation)
            {
                return Task.FromResult(Result.Failure(Errors.StockUnavailable));
            }

            ReplayCount++;
            return Task.FromResult(Result.Success());
        }
    }
}
