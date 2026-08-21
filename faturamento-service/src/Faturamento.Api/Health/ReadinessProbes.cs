using Faturamento.Infrastructure.Persistence;
using StackExchange.Redis;

namespace Faturamento.Api.Health;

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

public sealed class RedisReadinessProbe : IRedisReadinessProbe, IAsyncDisposable
{
    private readonly ConfigurationOptions _options;
    private readonly object _sync = new();
    private Task<ConnectionMultiplexer>? _connectionTask;

    public RedisReadinessProbe(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _options = ConfigurationOptions.Parse(connectionString);
        _options.AbortOnConnectFail = false;
        _options.ConnectTimeout = 3_000;
        _options.AsyncTimeout = 3_000;
    }

    public async Task<bool> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            var connection = await GetConnectionAsync(cancellationToken).ConfigureAwait(false);
            var latency = await connection.GetDatabase().PingAsync()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            return latency >= TimeSpan.Zero;
        }
        catch (Exception exception) when (
            exception is RedisException or TimeoutException or OperationCanceledException)
        {
            ResetFaultedConnection();
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task<ConnectionMultiplexer>? connectionTask;
        lock (_sync)
        {
            connectionTask = _connectionTask;
            _connectionTask = null;
        }

        if (connectionTask is null)
        {
            return;
        }

        try
        {
            var connection = await connectionTask.ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // A connection that never completed successfully has nothing left to dispose.
        }
    }

    private Task<ConnectionMultiplexer> GetConnectionTask()
    {
        lock (_sync)
        {
            return _connectionTask ??= ConnectionMultiplexer.ConnectAsync(_options);
        }
    }

    private async Task<ConnectionMultiplexer> GetConnectionAsync(
        CancellationToken cancellationToken) =>
        await GetConnectionTask().WaitAsync(cancellationToken).ConfigureAwait(false);

    private void ResetFaultedConnection()
    {
        lock (_sync)
        {
            if (_connectionTask?.IsFaulted == true || _connectionTask?.IsCanceled == true)
            {
                _connectionTask = null;
            }
        }
    }
}
