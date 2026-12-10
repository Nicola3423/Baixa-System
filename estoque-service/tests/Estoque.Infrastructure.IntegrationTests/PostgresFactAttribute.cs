namespace Estoque.Infrastructure.IntegrationTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(PostgresIntegrationTests.VariavelStringConexao)))
        {
            Skip = $"Defina {PostgresIntegrationTests.VariavelStringConexao} para executar este teste.";
        }
    }
}
