using Npgsql;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public const string ConnectionStringVariable = "FATURAMENTO_TEST_DATABASE_URL";

    public PostgresFactAttribute()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Skip = $"Defina {ConnectionStringVariable} para executar o teste PostgreSQL.";
            return;
        }

        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            if (string.IsNullOrWhiteSpace(settings.Database) ||
                !settings.Database.Contains("test", StringComparison.OrdinalIgnoreCase))
            {
                Skip = "O banco informado deve possuir 'test' no nome para proteger dados reais.";
            }
        }
        catch (ArgumentException)
        {
            Skip = $"{ConnectionStringVariable} não contém uma connection string Npgsql válida.";
        }
    }

    public static string GetConnectionString() =>
        Environment.GetEnvironmentVariable(ConnectionStringVariable)!;
}
