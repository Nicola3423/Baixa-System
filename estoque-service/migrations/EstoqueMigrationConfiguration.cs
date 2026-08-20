using Estoque.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Estoque.Migrations;

public static class EstoqueMigrationConfiguration
{
    public static void ConfigureOptions(
        DbContextOptionsBuilder<EstoqueDbContext> options,
        string connectionString) =>
        options.UseNpgsql(connectionString, postgres =>
        {
            postgres.MigrationsAssembly(
                typeof(EstoqueMigrationConfiguration).Assembly.FullName);
            postgres.MigrationsHistoryTable(MigrationCatalog.HistoryTable, "public");
        });
}

public sealed class EstoqueDesignTimeDbContextFactory :
    IDesignTimeDbContextFactory<EstoqueDbContext>
{
    public EstoqueDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ESTOQUE_MIGRATION_DATABASE_URL") ??
            "Host=localhost;Database=estoque_design;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<EstoqueDbContext>();
        EstoqueMigrationConfiguration.ConfigureOptions(options, connectionString);
        return new EstoqueDbContext(options.Options);
    }
}
