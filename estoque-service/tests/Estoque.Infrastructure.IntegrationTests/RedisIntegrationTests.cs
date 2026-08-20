using Estoque.Infrastructure.Cache;

namespace Estoque.Infrastructure.IntegrationTests;

public sealed class RedisIntegrationTests
{
    [RedisFact]
    public async Task ConnectionManager_PingsTheNativeRedisService()
    {
        var connectionString = Environment.GetEnvironmentVariable("REDIS_TEST_URL")!;
        await using var manager = new RedisConnectionManager(connectionString);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var healthy = await manager.IsHealthyAsync(timeout.Token);

        Assert.True(healthy);
    }
}
