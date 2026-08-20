using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Faturamento.Migrations;

public static class FaturamentoMigrationDbContext
{
    public static void ConfigureOptions(
        DbContextOptionsBuilder<FaturamentoDbContext> options,
        string connectionString) =>
        options.UseNpgsql(connectionString, postgres =>
        {
            postgres.MigrationsAssembly(typeof(FaturamentoMigrationDbContext).Assembly.FullName);
            postgres.MigrationsHistoryTable(MigrationCatalog.HistoryTable, "public");
        });
}

public sealed class FaturamentoDesignTimeDbContextFactory :
    IDesignTimeDbContextFactory<FaturamentoDbContext>
{
    public FaturamentoDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("FATURAMENTO_MIGRATION_DATABASE_URL") ??
            "Host=localhost;Database=faturamento_design;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<FaturamentoDbContext>();
        FaturamentoMigrationDbContext.ConfigureOptions(options, connectionString);
        return new FaturamentoDbContext(options.Options);
    }
}
