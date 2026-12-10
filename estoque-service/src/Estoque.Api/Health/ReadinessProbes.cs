using Estoque.Infrastructure.Cache;
using Estoque.Infrastructure.Persistence;

namespace Estoque.Api.Health;

public interface IDatabaseReadinessProbe
{
    Task<bool> VerificarAsync(CancellationToken cancellationToken);
}

public interface IRedisReadinessProbe
{
    Task<bool> VerificarAsync(CancellationToken cancellationToken);
}

public sealed class DatabaseReadinessProbe : IDatabaseReadinessProbe
{
    private readonly DatabaseManager _bancoDados;

    public DatabaseReadinessProbe(DatabaseManager bancoDados)
    {
        _bancoDados = bancoDados;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        _bancoDados.EstaSaudavelAsync(cancellationToken);
}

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
