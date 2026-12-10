namespace Estoque.Infrastructure.IntegrationTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RedisFactAttribute : FactAttribute
{
    public RedisFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("REDIS_TEST_URL")))
        {
            Skip = "Defina REDIS_TEST_URL para executar os testes de integração do Redis.";
        }
    }
}
