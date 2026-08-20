namespace Estoque.Infrastructure.IntegrationTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable(PostgresIntegrationTests.ConnectionStringVariable)))
        {
            Skip = $"Defina {PostgresIntegrationTests.ConnectionStringVariable} para executar este teste.";
        }
    }
}
