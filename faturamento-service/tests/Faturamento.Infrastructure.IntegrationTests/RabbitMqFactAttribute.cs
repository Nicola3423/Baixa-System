namespace Faturamento.Infrastructure.IntegrationTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RabbitMqFactAttribute : FactAttribute
{
    public const string VariavelConexao = "RABBITMQ_TEST_URL";

    public RabbitMqFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(VariavelConexao)))
        {
            Skip = $"Defina {VariavelConexao} para executar testes de integração RabbitMQ.";
        }
    }
}
