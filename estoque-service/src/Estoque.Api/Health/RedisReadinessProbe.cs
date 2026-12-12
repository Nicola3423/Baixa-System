using Estoque.Infrastructure.Cache;

namespace Estoque.Api.Health;

public sealed class RedisReadinessProbe : IRedisReadinessProbe
{
    private readonly RedisConnectionManager _redis;

    public RedisReadinessProbe(RedisConnectionManager redis)
    {
        _redis = redis;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        _redis.EstaSaudavelAsync(cancellationToken);
}
