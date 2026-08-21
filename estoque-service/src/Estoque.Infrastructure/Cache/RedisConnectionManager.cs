using StackExchange.Redis;

namespace Estoque.Infrastructure.Cache;

/// <summary>
/// Lazily creates the Redis connection so an unavailable cache never prevents process startup.
/// </summary>
public sealed class RedisConnectionManager : IAsyncDisposable
{
    private const int HealthCheckTimeoutSeconds = 3;
    private readonly Lazy<Task<ConnectionMultiplexer>> _connection;

    public RedisConnectionManager(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var options = ConfigurationOptions.Parse(connectionString);
        options.AbortOnConnectFail = false;
        options.ConnectRetry = 1;
        options.ConnectTimeout = 3_000;
        options.AsyncTimeout = 3_000;
        options.ClientName = "estoque-service";

        _connection = new Lazy<Task<ConnectionMultiplexer>>(
            () => ConnectionMultiplexer.ConnectAsync(options),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(HealthCheckTimeoutSeconds));

        try
        {
            var connection = await _connection.Value.WaitAsync(timeout.Token).ConfigureAwait(false);
            await connection.GetDatabase().PingAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_connection.IsValueCreated)
        {
            return;
        }

        try
        {
            var connection = await _connection.Value.ConfigureAwait(false);
            await connection.CloseAsync().ConfigureAwait(false);
            connection.Dispose();
        }
        catch (RedisException)
        {
            // Shutdown must remain best effort when Redis is unavailable.
        }
    }
}

