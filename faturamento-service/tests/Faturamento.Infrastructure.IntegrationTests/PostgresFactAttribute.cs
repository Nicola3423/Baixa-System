using Npgsql;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public const string VariavelStringConexao = "FATURAMENTO_TEST_DATABASE_URL";

    public PostgresFactAttribute()
    {
        var stringConexao = Environment.GetEnvironmentVariable(VariavelStringConexao);
        if (string.IsNullOrWhiteSpace(stringConexao))
        {
            Skip = $"Defina {VariavelStringConexao} para executar o teste PostgreSQL.";
            return;
        }

        try
        {
            var configuracoes = new NpgsqlConnectionStringBuilder(stringConexao);
            if (string.IsNullOrWhiteSpace(configuracoes.Database) ||
                !configuracoes.Database.Contains("test", StringComparison.OrdinalIgnoreCase))
            {
                Skip = "O banco informado deve possuir 'test' no nome para proteger dados reais.";
            }
        }
        catch (ArgumentException)
        {
            Skip = $"{VariavelStringConexao} não contém uma connection string Npgsql válida.";
        }
    }

    public static string ObterStringConexao() =>
        Environment.GetEnvironmentVariable(VariavelStringConexao)!;
}
