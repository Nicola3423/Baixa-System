using Estoque.Infrastructure.Cache;
using Estoque.Infrastructure.Persistence;

namespace Estoque.Api.Health;

public interface IDatabaseReadinessProbe
{
    Task<bool> CheckAsync(CancellationToken cancellationToken);
}

public interface IRedisReadinessProbe
{
    Task<bool> CheckAsync(CancellationToken cancellationToken);
}

public sealed class DatabaseReadinessProbe : IDatabaseReadinessProbe
{
    private readonly DatabaseManager _database;

    public DatabaseReadinessProbe(DatabaseManager database)
    {
        _database = database;
    }

    public Task<bool> CheckAsync(CancellationToken cancellationToken) =>
        _database.IsHealthyAsync(cancellationToken);
}

public sealed class RedisReadinessProbe : IRedisReadinessProbe
{
    private readonly RedisConnectionManager _redis;

    public RedisReadinessProbe(RedisConnectionManager redis)
    {
        _redis = redis;
    }

    public Task<bool> CheckAsync(CancellationToken cancellationToken) =>
        _redis.IsHealthyAsync(cancellationToken);
}

