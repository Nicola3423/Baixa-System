using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Faturamento.Migrations;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (!MigrationCommand.TryParse(args, out var command, out var error))
        {
            Console.Error.WriteLine(error);
            MigrationCommand.PrintUsage();
            return 2;
        }

        try
        {
            var connectionString = MigrationConnection.Configure(
                command!.ConnectionString,
                "faturamento-ef-migrations");
            var options = new DbContextOptionsBuilder<FaturamentoDbContext>();
            FaturamentoMigrationDbContext.ConfigureOptions(options, connectionString);
            await using var context = new FaturamentoDbContext(options.Options);
            var migrationIds = context.Database.GetMigrations().ToArray();
            if (migrationIds.Length == 0)
            {
                throw new InvalidOperationException("No billing EF Core migrations were discovered.");
            }

            using var migrationLock = MigrationExecutionLock.Acquire(
                connectionString,
                2_041_306_002);
            migrationLock.PrepareHistory(
                migrationIds,
                MigrationCatalog.HistoryTable,
                MigrationCatalog.HistoryIndex,
                MigrationCatalog.LegacyHistoryTable,
                "notas_fiscais");

            context.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

            if (command.Operation == MigrationOperation.Up)
            {
                await context.Database.MigrateAsync();
            }
            else
            {
                var applied = (await context.Database.GetAppliedMigrationsAsync()).ToArray();
                var steps = command.Steps == int.MaxValue
                    ? applied.Length
                    : command.Steps;
                if (steps > applied.Length)
                {
                    throw new InvalidOperationException(
                        $"Cannot roll back {steps} migration(s); only {applied.Length} are applied.");
                }

                var targetIndex = applied.Length - steps - 1;
                var target = targetIndex < 0
                    ? Microsoft.EntityFrameworkCore.Migrations.Migration.InitialDatabase
                    : applied[targetIndex];
                var migrator = context.GetService<IMigrator>();
                await migrator.MigrateAsync(target);
            }

            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"EF Core migration failed: {exception.Message}");
            return 1;
        }
    }
}

internal static class MigrationCatalog
{
    public const string HistoryTable = "__EFMigrationsHistory_Faturamento";
    public const string HistoryIndex = "ux_ef_migrations_history_faturamento_id";
    public const string LegacyHistoryTable = "faturamento_migration_versions";
}

internal static class MigrationConnection
{
    private const string MigrationOptions =
        "-c statement_timeout=300000 -c lock_timeout=3000";

    public static string Configure(string connectionString, string applicationName)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = applicationName,
            Timeout = 15,
            CommandTimeout = 300,
            MinPoolSize = 0,
            MaxPoolSize = 2,
        };

        settings.Options = string.IsNullOrWhiteSpace(settings.Options)
            ? MigrationOptions
            : $"{settings.Options} {MigrationOptions}";

        return settings.ConnectionString;
    }
}

internal sealed class MigrationExecutionLock : IDisposable
{
    private const string ProductVersion = "8.0.11";
    private readonly NpgsqlConnection _connection;

    private MigrationExecutionLock(NpgsqlConnection connection) =>
        _connection = connection;

    public static MigrationExecutionLock Acquire(string connectionString, long lockKey)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            Timeout = 15,
            CommandTimeout = 300,
            ApplicationName = "faturamento-ef-migrations-lock",
        };

        var connection = new NpgsqlConnection(settings.ConnectionString);
        try
        {
            connection.Open();
            using var command = new NpgsqlCommand(
                "SELECT pg_try_advisory_lock(@lock_key);",
                connection);
            command.Parameters.AddWithValue("lock_key", lockKey);
            if (command.ExecuteScalar() is not true)
            {
                throw new InvalidOperationException(
                    "Another billing migration process is already running.");
            }

            return new MigrationExecutionLock(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void PrepareHistory(
        IReadOnlyList<string> migrationIds,
        string historyTable,
        string historyIndex,
        string legacyHistoryTable,
        string domainTable)
    {
        EnsureEfHistoryTable(historyTable, historyIndex);
        EnsureContiguousPrefix(ReadEfHistory(historyTable), migrationIds, "EF Core");
        AdoptLegacyHistory(migrationIds, historyTable, legacyHistoryTable);

        var applied = ReadEfHistory(historyTable);
        EnsureContiguousPrefix(applied, migrationIds, "EF Core");

        if (applied.Count == 0 && RelationExists(domainTable))
        {
            throw new InvalidOperationException(
                "The billing schema exists without a recognized EF Core migration history. " +
                "Use a fresh database or perform a controlled baseline.");
        }
    }

    private void EnsureEfHistoryTable(string tableName, string indexName)
    {
        using (var tableCommand = new NpgsqlCommand($$"""
            CREATE TABLE IF NOT EXISTS public."{{tableName}}" (
                "MigrationId" VARCHAR(150) NOT NULL,
                "ProductVersion" VARCHAR(32) NOT NULL
            );
            """, _connection))
        {
            tableCommand.ExecuteNonQuery();
        }

        bool? indexIsReady;
        using (var checkCommand = new NpgsqlCommand("""
            SELECT i.indisvalid
               AND i.indisready
               AND i.indisunique
               AND i.indnkeyatts = 1
               AND i.indnatts = 1
               AND i.indexprs IS NULL
               AND i.indpred IS NULL
               AND a.attname = 'MigrationId'
            FROM pg_index AS i
            JOIN pg_class AS idx ON idx.oid = i.indexrelid
            JOIN pg_namespace AS ns ON ns.oid = idx.relnamespace
            JOIN pg_attribute AS a
              ON a.attrelid = i.indrelid
             AND a.attnum = i.indkey[0]
            WHERE ns.nspname = 'public'
              AND idx.relname = @index_name;
            """, _connection))
        {
            checkCommand.Parameters.AddWithValue("index_name", indexName);
            indexIsReady = checkCommand.ExecuteScalar() as bool?;
        }

        if (indexIsReady is true)
        {
            return;
        }

        using (var dropCommand = new NpgsqlCommand(
            $"DROP INDEX CONCURRENTLY IF EXISTS public.\"{indexName}\";",
            _connection))
        {
            dropCommand.ExecuteNonQuery();
        }

        using var createCommand = new NpgsqlCommand(
            $"CREATE UNIQUE INDEX CONCURRENTLY \"{indexName}\" " +
            $"ON public.\"{tableName}\" (\"MigrationId\");",
            _connection);
        createCommand.ExecuteNonQuery();
    }

    private void AdoptLegacyHistory(
        IReadOnlyList<string> migrationIds,
        string historyTable,
        string legacyHistoryTable)
    {
        if (!RelationExists(legacyHistoryTable))
        {
            return;
        }

        var legacyVersions = new List<long>();
        using (var readCommand = new NpgsqlCommand(
            $"SELECT version FROM public.\"{legacyHistoryTable}\" ORDER BY version;",
            _connection))
        using (var reader = readCommand.ExecuteReader())
        {
            while (reader.Read())
            {
                legacyVersions.Add(reader.GetInt64(0));
            }
        }

        var expectedLegacy = Enumerable.Range(1, legacyVersions.Count)
            .Select(value => (long)value)
            .ToArray();
        if (!legacyVersions.SequenceEqual(expectedLegacy) || legacyVersions.Count > migrationIds.Count)
        {
            throw new InvalidOperationException(
                "Legacy billing migration history is not a contiguous supported prefix.");
        }

        if (legacyVersions.Count == 0)
        {
            return;
        }

        using var transaction = _connection.BeginTransaction();
        for (var index = 0; index < legacyVersions.Count; index++)
        {
            using var insertCommand = new NpgsqlCommand($$"""
                INSERT INTO public."{{historyTable}}" ("MigrationId", "ProductVersion")
                VALUES (@migration_id, @product_version)
                ON CONFLICT ("MigrationId") DO NOTHING;
                """, _connection, transaction);
            insertCommand.Parameters.AddWithValue("migration_id", migrationIds[index]);
            insertCommand.Parameters.AddWithValue("product_version", ProductVersion);
            insertCommand.ExecuteNonQuery();
        }

        using (var dropLegacyCommand = new NpgsqlCommand(
            $"DROP TABLE public.\"{legacyHistoryTable}\";",
            _connection,
            transaction))
        {
            dropLegacyCommand.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private List<string> ReadEfHistory(string tableName)
    {
        var migrations = new List<string>();
        using var command = new NpgsqlCommand(
            $"SELECT \"MigrationId\" FROM public.\"{tableName}\" ORDER BY \"MigrationId\";",
            _connection);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            migrations.Add(reader.GetString(0));
        }

        return migrations;
    }

    private static void EnsureContiguousPrefix(
        IReadOnlyList<string> applied,
        IReadOnlyList<string> available,
        string historyKind)
    {
        if (applied.Count > available.Count ||
            !applied.SequenceEqual(available.Take(applied.Count)))
        {
            throw new InvalidOperationException(
                $"{historyKind} billing migration history is not a supported contiguous prefix.");
        }
    }

    private bool RelationExists(string relationName)
    {
        using var command = new NpgsqlCommand(
            "SELECT to_regclass('public.' || @relation_name) IS NOT NULL;",
            _connection);
        command.Parameters.AddWithValue("relation_name", relationName);
        return command.ExecuteScalar() is true;
    }

    public void Dispose() => _connection.Dispose();
}

internal enum MigrationOperation
{
    Up,
    Down,
}

internal sealed record MigrationCommand(
    MigrationOperation Operation,
    string ConnectionString,
    int Steps)
{
    public static bool TryParse(
        string[] args,
        out MigrationCommand? command,
        out string? error)
    {
        command = null;
        error = null;

        if (args.Length is < 1 or > 2)
        {
            error = "Expected: up, or down [steps].";
            return false;
        }

        var connectionString =
            Environment.GetEnvironmentVariable("FATURAMENTO_MIGRATION_DATABASE_URL") ??
            Environment.GetEnvironmentVariable("MIGRATION_DATABASE_URL");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            error = "FATURAMENTO_MIGRATION_DATABASE_URL is required.";
            return false;
        }

        if (string.Equals(args[0], "up", StringComparison.OrdinalIgnoreCase) && args.Length == 1)
        {
            command = new MigrationCommand(MigrationOperation.Up, connectionString, 0);
            return true;
        }

        if (string.Equals(args[0], "down", StringComparison.OrdinalIgnoreCase))
        {
            var steps = 1;
            if (args.Length == 2 && string.Equals(args[1], "all", StringComparison.OrdinalIgnoreCase))
            {
                steps = int.MaxValue;
            }
            else if (args.Length == 2 && (!int.TryParse(args[1], out steps) || steps <= 0))
            {
                error = "The rollback step count must be a positive integer or 'all'.";
                return false;
            }

            command = new MigrationCommand(MigrationOperation.Down, connectionString, steps);
            return true;
        }

        error = "Invalid migration operation or step count.";
        return false;
    }

    public static void PrintUsage() =>
        Console.Error.WriteLine("Usage: dotnet run --project migrations -- up|down [steps|all]");
}
