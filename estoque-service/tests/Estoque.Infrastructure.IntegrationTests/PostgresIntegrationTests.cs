using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.ValueObjects;
using Estoque.Infrastructure.Persistence;
using Estoque.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using System.Diagnostics;

namespace Estoque.Infrastructure.IntegrationTests;

public sealed class PostgresIntegrationTests
{
    public const string ConnectionStringVariable = "ESTOQUE_TEST_DATABASE_URL";

    private static readonly DateTimeOffset Now =
        new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 1, 1, "produto.invalid_id")]
    [InlineData(1, 0, 1, "produto.invalid_version")]
    [InlineData(1, 1, 0, "produto.invalid_debit_quantity")]
    public async Task DebitRejectsUnsafeArgumentsBeforeOpeningTheDatabase(
        int idSelector,
        long version,
        int quantity,
        string expectedErrorCode)
    {
        await using var database = DatabaseManager.Create(
            "Host=127.0.0.1;Port=1;Database=unreachable;Username=test;Password=test");
        await using var dbContext = CreateDbContext(database);
        var repository = new EfProdutoRepository(dbContext);
        var id = idSelector == 0 ? Guid.Empty : Guid.NewGuid();

        var result = await repository.UpdateSaldoAsync(id, version, quantity, CancellationToken.None);

        Assert.Equal(expectedErrorCode, result.Error.Code);
    }

    [PostgresFact]
    public async Task CrudHonorsSoftDeleteAndAllowsCodeReuse()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var repository = new EfProdutoRepository(dbContext);
        var product = CreateProduct("SKU-SOFT-DELETE", 10);

        var created = await repository.CreateAsync(product, CancellationToken.None);
        var fetched = await repository.GetByIdAsync(product.Id, CancellationToken.None);
        var listed = await repository.ListActiveAsync(null, 10, CancellationToken.None);
        var deleted = await repository.SoftDeleteAsync(product.Id, 1, CancellationToken.None);
        var fetchedAfterDelete = await repository.GetByIdAsync(product.Id, CancellationToken.None);
        var reused = await repository.CreateAsync(
            CreateProduct("SKU-SOFT-DELETE", 1),
            CancellationToken.None);

        Assert.True(created.IsSuccess);
        Assert.True(fetched.IsSuccess);
        Assert.Single(listed.Value!);
        Assert.True(deleted.IsSuccess);
        Assert.Equal(Errors.ProductNotFound, fetchedAfterDelete.Error);
        Assert.True(reused.IsSuccess);
    }

    [PostgresFact]
    public async Task BatchProductResolution_IsSetBasedOrderedAndExcludesSoftDeletedRows()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var repository = new EfProdutoRepository(dbContext);
        var first = CreateProduct("SKU-RESOLVE-A", 4);
        var second = CreateProduct("SKU-RESOLVE-B", 8);
        var deleted = CreateProduct("SKU-RESOLVE-DELETED", 1);
        Assert.True((await repository.CreateAsync(first, CancellationToken.None)).IsSuccess);
        Assert.True((await repository.CreateAsync(second, CancellationToken.None)).IsSuccess);
        Assert.True((await repository.CreateAsync(deleted, CancellationToken.None)).IsSuccess);
        Assert.True((await repository.SoftDeleteAsync(
            deleted.Id,
            deleted.Version,
            CancellationToken.None)).IsSuccess);

        var ordered = await repository.ResolveActiveByIdsAsync(
            [second.Id, first.Id],
            CancellationToken.None);
        var incomplete = await repository.ResolveActiveByIdsAsync(
            [first.Id, deleted.Id],
            CancellationToken.None);

        Assert.True(ordered.IsSuccess);
        Assert.Equal([second.Id, first.Id], ordered.Value!.Select(product => product.Id));
        Assert.Equal(Errors.ProductLookupIncomplete, incomplete.Error);
    }

    [PostgresFact]
    public async Task ConcurrentDebitsWithTheSameVersionAllowExactlyOneWinner()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var setupContext = CreateDbContext(database);
        var setupRepository = new EfProdutoRepository(setupContext);
        var product = CreateProduct("SKU-CONCURRENT", 10);
        Assert.True((await setupRepository.CreateAsync(product, CancellationToken.None)).IsSuccess);

        await using var firstContext = CreateDbContext(database);
        await using var secondContext = CreateDbContext(database);
        var firstRepository = new EfProdutoRepository(firstContext);
        var secondRepository = new EfProdutoRepository(secondContext);
        var first = firstRepository.UpdateSaldoAsync(product.Id, 1, 3, CancellationToken.None);
        var second = secondRepository.UpdateSaldoAsync(product.Id, 1, 3, CancellationToken.None);
        var results = await Task.WhenAll(first, second);
        await using var readContext = CreateDbContext(database);
        var current = await new EfProdutoRepository(readContext)
            .GetByIdAsync(product.Id, CancellationToken.None);

        Assert.Single(results, result => result.IsSuccess);
        var failed = Assert.Single(results, result => result.IsFailure);
        Assert.Equal(Errors.VersionConflict, failed.Error);
        Assert.True(current.IsSuccess);
        Assert.Equal(7, current.Value!.Saldo);
        Assert.Equal(2, current.Value.Version);
    }

    [PostgresFact]
    public async Task DebitRejectsInsufficientStockWithoutChangingTheRow()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var repository = new EfProdutoRepository(dbContext);
        var product = CreateProduct("SKU-INSUFFICIENT", 2);
        Assert.True((await repository.CreateAsync(product, CancellationToken.None)).IsSuccess);

        var debit = await repository.UpdateSaldoAsync(product.Id, 1, 3, CancellationToken.None);
        var current = await repository.GetByIdAsync(product.Id, CancellationToken.None);

        Assert.Equal(Errors.InsufficientStock, debit.Error);
        Assert.Equal(2, current.Value!.Saldo);
        Assert.Equal(1, current.Value.Version);
    }

    [PostgresFact]
    public async Task KeysetPaginationUsesCodeOrderingWithoutDuplicates()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var repository = new EfProdutoRepository(dbContext);
        foreach (var code in new[] { "C", "A", "B" })
        {
            Assert.True((await repository.CreateAsync(
                CreateProduct(code, 1),
                CancellationToken.None)).IsSuccess);
        }

        var firstPage = await repository.ListActiveAsync(null, 2, CancellationToken.None);
        var after = firstPage.Value![^1].Codigo;
        var secondPage = await repository.ListActiveAsync(after, 2, CancellationToken.None);

        Assert.Equal(new[] { "A", "B" }, firstPage.Value.Select(item => item.Codigo.Value));
        Assert.Equal(new[] { "C" }, secondPage.Value!.Select(item => item.Codigo.Value));
    }

    [PostgresFact]
    public async Task PoolAllowsOnlyFiveCheckedOutConnections()
    {
        await using var database = CreateDatabase();
        var connections = new List<NpgsqlConnection>();

        try
        {
            for (var index = 0; index < DatabaseManager.MaximumPoolSize; index++)
            {
                connections.Add(await database.OpenConnectionAsync(CancellationToken.None));
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await database.OpenConnectionAsync(timeout.Token));
        }
        finally
        {
            foreach (var connection in connections)
            {
                await connection.DisposeAsync();
            }
        }
    }

    [PostgresFact]
    public async Task ActiveListProjectionCanUseTheCoveringIndex()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var settings = new NpgsqlCommand(
                         "SET LOCAL enable_seqscan = off;",
                         connection,
                         transaction))
        {
            await settings.ExecuteNonQueryAsync();
        }

        const string sql = """
            EXPLAIN (COSTS OFF)
            SELECT id, codigo, descricao, saldo, version, created_at, updated_at,
                   NULL::timestamptz AS deleted_at
            FROM produtos
            WHERE deleted_at IS NULL
            ORDER BY codigo ASC
            LIMIT 20;
            """;
        await using var explain = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await explain.ExecuteReaderAsync();
        var plan = new List<string>();
        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(0));
        }

        Assert.Contains(plan, line => line.Contains(
            "Index Only Scan using ux_produtos_codigo_ativos_covering",
            StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task LockedMutationReturnsTimeoutWithinTheRepositoryDeadline()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var repository = new EfProdutoRepository(dbContext);
        var product = CreateProduct("SKU-LOCKED", 10);
        Assert.True((await repository.CreateAsync(product, CancellationToken.None)).IsSuccess);

        await using var blocker = await database.OpenConnectionAsync(CancellationToken.None);
        await using var transaction = await blocker.BeginTransactionAsync();
        await using (var lockCommand = new NpgsqlCommand(
                         "SELECT id FROM produtos WHERE id = $1 FOR UPDATE;",
                         blocker,
                         transaction))
        {
            lockCommand.Parameters.Add(new NpgsqlParameter
            {
                NpgsqlDbType = NpgsqlDbType.Uuid,
                Value = product.Id,
            });
            await lockCommand.ExecuteScalarAsync();
        }

        var stopwatch = Stopwatch.StartNew();
        var result = await repository.UpdateSaldoAsync(product.Id, 1, 1, CancellationToken.None);
        stopwatch.Stop();

        Assert.Equal(Errors.DatabaseTimeout, result.Error);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(6));
    }

    [PostgresFact]
    public async Task MigrationConfiguredRoleTimeoutsAreActive()
    {
        await using var database = CreateDatabase();
        await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
        await using var statementCommand = new NpgsqlCommand("SHOW statement_timeout;", connection);
        await using var lockCommand = new NpgsqlCommand("SHOW lock_timeout;", connection);

        var statementTimeout = (string?)await statementCommand.ExecuteScalarAsync();
        var lockTimeout = (string?)await lockCommand.ExecuteScalarAsync();

        Assert.Equal("10s", statementTimeout);
        Assert.Equal("3s", lockTimeout);
    }

    [PostgresFact]
    public async Task BatchDebit_IsAtomicAndReplaysWithoutDebitingAgain()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var products = new EfProdutoRepository(dbContext);
        var batches = new EfEstoqueBaixaRepository(dbContext);
        var first = CreateProduct("SKU-BATCH-FIRST", 10);
        var second = CreateProduct("SKU-BATCH-SECOND", 8);
        Assert.True((await products.CreateAsync(first, CancellationToken.None)).IsSuccess);
        Assert.True((await products.CreateAsync(second, CancellationToken.None)).IsSuccess);
        var operationId = Guid.NewGuid();
        var items = new[]
        {
            new BaixaEstoqueItem(first.Id, 3),
            new BaixaEstoqueItem(second.Id, 2),
        };

        var applied = await batches.DebitBatchAsync(
            operationId,
            $"nf-impressao:{operationId:D}",
            new string('a', 64),
            items,
            CancellationToken.None);
        var replayed = await batches.DebitBatchAsync(
            operationId,
            $"nf-impressao:{operationId:D}",
            new string('a', 64),
            items,
            CancellationToken.None);
        var currentFirst = await products.GetByIdAsync(first.Id, CancellationToken.None);
        var currentSecond = await products.GetByIdAsync(second.Id, CancellationToken.None);

        Assert.True(applied.IsSuccess);
        Assert.False(applied.Value!.Replayed);
        Assert.True(replayed.IsSuccess);
        Assert.True(replayed.Value!.Replayed);
        Assert.Equal(7, currentFirst.Value!.Saldo);
        Assert.Equal(6, currentSecond.Value!.Saldo);
        Assert.Equal(2, currentFirst.Value.Version);
        Assert.Equal(2, currentSecond.Value.Version);
    }

    [PostgresFact]
    public async Task BatchDebit_InsufficientStockRollsBackEveryProductAndIdempotencyRow()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var products = new EfProdutoRepository(dbContext);
        var batches = new EfEstoqueBaixaRepository(dbContext);
        var enough = CreateProduct("SKU-BATCH-ENOUGH", 10);
        var insufficient = CreateProduct("SKU-BATCH-INSUFFICIENT", 1);
        Assert.True((await products.CreateAsync(enough, CancellationToken.None)).IsSuccess);
        Assert.True((await products.CreateAsync(insufficient, CancellationToken.None)).IsSuccess);
        var operationId = Guid.NewGuid();

        var failed = await batches.DebitBatchAsync(
            operationId,
            $"nf-impressao:{operationId:D}",
            new string('b', 64),
            [
                new BaixaEstoqueItem(enough.Id, 4),
                new BaixaEstoqueItem(insufficient.Id, 2),
            ],
            CancellationToken.None);
        var currentEnough = await products.GetByIdAsync(enough.Id, CancellationToken.None);
        var currentInsufficient = await products.GetByIdAsync(insufficient.Id, CancellationToken.None);

        Assert.Equal(Errors.InsufficientStock, failed.Error);
        Assert.Equal(10, currentEnough.Value!.Saldo);
        Assert.Equal(1, currentInsufficient.Value!.Saldo);
        Assert.Equal(1, currentEnough.Value.Version);
        Assert.Equal(1, currentInsufficient.Value.Version);

        await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM idempotency_keys WHERE resource_id = $1;",
            connection);
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Uuid,
            Value = operationId,
        });
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
    }

    [PostgresFact]
    public async Task BatchDebit_RejectsKeyOrOperationReuseWithDifferentRequest()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var dbContext = CreateDbContext(database);
        var products = new EfProdutoRepository(dbContext);
        var batches = new EfEstoqueBaixaRepository(dbContext);
        var product = CreateProduct("SKU-BATCH-CONFLICT", 10);
        Assert.True((await products.CreateAsync(product, CancellationToken.None)).IsSuccess);
        var operationId = Guid.NewGuid();
        const string key = "shared-idempotency-key";

        var original = await batches.DebitBatchAsync(
            operationId,
            key,
            new string('c', 64),
            [new BaixaEstoqueItem(product.Id, 1)],
            CancellationToken.None);
        var sameKeyDifferentPayload = await batches.DebitBatchAsync(
            operationId,
            key,
            new string('d', 64),
            [new BaixaEstoqueItem(product.Id, 2)],
            CancellationToken.None);
        var sameOperationDifferentKey = await batches.DebitBatchAsync(
            operationId,
            "another-key",
            new string('c', 64),
            [new BaixaEstoqueItem(product.Id, 1)],
            CancellationToken.None);
        var current = await products.GetByIdAsync(product.Id, CancellationToken.None);

        Assert.True(original.IsSuccess);
        Assert.Equal(Errors.IdempotencyConflict, sameKeyDifferentPayload.Error);
        Assert.Equal(Errors.IdempotencyConflict, sameOperationDifferentKey.Error);
        Assert.Equal(9, current.Value!.Saldo);
        Assert.Equal(2, current.Value.Version);
    }

    [PostgresFact]
    public async Task ConcurrentBatchRetriesProduceOneDebitAndOneReplay()
    {
        await using var database = CreateDatabase();
        await ResetProductsAsync(database);
        await using var productContext = CreateDbContext(database);
        var products = new EfProdutoRepository(productContext);
        var product = CreateProduct("SKU-BATCH-CONCURRENT", 10);
        Assert.True((await products.CreateAsync(product, CancellationToken.None)).IsSuccess);
        var operationId = Guid.NewGuid();
        var key = $"nf-impressao:{operationId:D}";
        var items = new[] { new BaixaEstoqueItem(product.Id, 3) };

        await using var firstContext = CreateDbContext(database);
        await using var secondContext = CreateDbContext(database);
        var firstBatch = new EfEstoqueBaixaRepository(firstContext);
        var secondBatch = new EfEstoqueBaixaRepository(secondContext);
        var first = firstBatch.DebitBatchAsync(
            operationId,
            key,
            new string('e', 64),
            items,
            CancellationToken.None);
        var second = secondBatch.DebitBatchAsync(
            operationId,
            key,
            new string('e', 64),
            items,
            CancellationToken.None);
        var results = await Task.WhenAll(first, second);
        var current = await products.GetByIdAsync(product.Id, CancellationToken.None);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Single(results, result => !result.Value!.Replayed);
        Assert.Single(results, result => result.Value!.Replayed);
        Assert.Equal(7, current.Value!.Saldo);
        Assert.Equal(2, current.Value.Version);
    }

    private static DatabaseManager CreateDatabase()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable)!;
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(settings.Database) ||
            !settings.Database.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{ConnectionStringVariable} deve apontar para um banco dedicado cujo nome contenha 'test'.");
        }

        return DatabaseManager.Create(settings.ConnectionString);
    }

    private static EstoqueDbContext CreateDbContext(DatabaseManager database)
    {
        var options = new DbContextOptionsBuilder<EstoqueDbContext>()
            .UseNpgsql(
                database.DataSource,
                postgres => postgres.CommandTimeout(5))
            .Options;
        return new EstoqueDbContext(options);
    }

    private static async Task ResetProductsAsync(DatabaseManager database)
    {
        await using var connection = await database.OpenConnectionAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(
            "TRUNCATE TABLE idempotency_keys, produtos;",
            connection)
        {
            CommandTimeout = 5,
        };
        await command.ExecuteNonQueryAsync();
    }

    private static Produto CreateProduct(string code, int stock) =>
        Produto.Create(code, $"Produto {code}", stock, new FixedTimeProvider(Now)).Value!;

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
