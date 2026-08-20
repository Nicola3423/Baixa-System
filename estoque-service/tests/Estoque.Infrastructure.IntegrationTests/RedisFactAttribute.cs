namespace Estoque.Infrastructure.IntegrationTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RedisFactAttribute : FactAttribute
{
    public RedisFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(
                Environment.GetEnvironmentVariable("REDIS_TEST_URL")))
        {
            Skip = "Set REDIS_TEST_URL to run Redis integration tests.";
        }
    }
}
