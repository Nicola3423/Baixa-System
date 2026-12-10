using Estoque.Infrastructure.Cache;

namespace Estoque.Infrastructure.IntegrationTests;

public sealed class RedisIntegrationTests
{
    [RedisFact]
    public async Task GerenciadorConexao_RespondePingDoServicoRedisNativo()
    {
        var stringConexao = Environment.GetEnvironmentVariable("REDIS_TEST_URL")!;
        await using var gerenciador = new RedisConnectionManager(stringConexao);

        using var tempoLimite = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var saudavel = await gerenciador.EstaSaudavelAsync(tempoLimite.Token);

        Assert.True(saudavel);
    }
}
