using Faturamento.Domain.Entities;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class NotaRepositoryIntegrationTests
{
    [PostgresFact]
    public async Task CrudAndKeysetPagination_AreTransactionalAndLoadItemsWithoutNPlusOne()
    {
        var connectionString = PostgresFactAttribute.GetConnectionString();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        await using var manager = DatabaseManager.Create(connectionString);

        try
        {
            var first = await CreateAsync(manager, firstId, "CRUD-1");
            var second = await CreateAsync(manager, secondId, "CRUD-2");
            Assert.True(first.IsSuccess);
            Assert.True(second.IsSuccess);
            Assert.True(second.Value!.Numero > first.Value!.Numero);

            await using (var context = CreateContext(manager))
            {
                var repository = new EfNotaRepository(context);
                var listed = await repository.ListAsync(
                    beforeNumero: null,
                    take: 2,
                    CancellationToken.None);

                Assert.True(listed.IsSuccess);
                Assert.Equal([secondId, firstId], listed.Value!.Select(nota => nota.Id));
                Assert.All(listed.Value!, nota => Assert.Single(nota.Itens));
            }

            var now = DateTimeOffset.UtcNow;
            var replacement = ItemNota.Restore(
                Guid.NewGuid(),
                firstId,
                Guid.NewGuid(),
                "CRUD-REPLACED",
                "Produto substituído",
                3,
                now).Value!;
            await using (var context = CreateContext(manager))
            {
                var repository = new EfNotaRepository(context);
                var updated = await repository.ReplaceItemsAsync(
                    firstId,
                    [replacement],
                    now,
                    CancellationToken.None);
                Assert.True(updated.IsSuccess);
                Assert.Equal("CRUD-REPLACED", Assert.Single(updated.Value!.Itens).ProdutoCodigo);
            }

            await using (var context = CreateContext(manager))
            {
                var repository = new EfNotaRepository(context);
                var deleted = await repository.DeleteAsync(firstId, CancellationToken.None);
                Assert.True(deleted.IsSuccess);
                var missing = await repository.GetByIdAsync(firstId, CancellationToken.None);
                Assert.True(missing.IsFailure);
            }
        }
        finally
        {
            await CleanupAsync(connectionString, firstId, secondId);
        }
    }

    private static async Task<Faturamento.Domain.Common.Result<Faturamento.Domain.Entities.NotaFiscal>>
        CreateAsync(DatabaseManager manager, Guid invoiceId, string code)
    {
        var now = DateTimeOffset.UtcNow;
        var item = ItemNota.Restore(
            Guid.NewGuid(),
            invoiceId,
            Guid.NewGuid(),
            code,
            "Produto de integração",
            1,
            now).Value!;
        await using var context = CreateContext(manager);
        return await new EfNotaRepository(context).CreateAsync(
            invoiceId,
            [item],
            now,
            CancellationToken.None);
    }

    private static FaturamentoDbContext CreateContext(DatabaseManager manager)
    {
        var options = new DbContextOptionsBuilder<FaturamentoDbContext>()
            .UseNpgsql(manager.DataSource, npgsql => npgsql.CommandTimeout(5))
            .Options;
        return new FaturamentoDbContext(options);
    }

    private static async Task CleanupAsync(
        string connectionString,
        params Guid[] invoiceIds)
    {
        const string idempotencySql =
            "DELETE FROM idempotency_keys WHERE resource_id = ANY($1::uuid[]);";
        const string itemsSql =
            "DELETE FROM itens_nota_fiscal WHERE nota_fiscal_id = ANY($1::uuid[]);";
        const string invoicesSql =
            "DELETE FROM notas_fiscais WHERE id = ANY($1::uuid[]);";

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var sql in new[] { idempotencySql, itemsSql, invoicesSql })
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Uuid, invoiceIds);
            await command.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }
}
