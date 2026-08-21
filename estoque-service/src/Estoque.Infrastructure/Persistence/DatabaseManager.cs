using Npgsql;

namespace Estoque.Infrastructure.Persistence;

/// <summary>
/// Owns the singleton Npgsql data source and its Neon-friendly connection pool.
/// Construction performs no network I/O, keeping liveness independent from PostgreSQL.
/// </summary>
public sealed class DatabaseManager : IAsyncDisposable
{
    public const int MaximumPoolSize = 5;

    private const int HealthCheckTimeoutSeconds = 3;
    private readonly NpgsqlDataSource _dataSource;
    private int _disposed;

    private DatabaseManager(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    /// <summary>
    /// Exposes the process-wide data source to EF Core without creating a second pool.
    /// </summary>
    public NpgsqlDataSource DataSource
    {
        get
        {
            ThrowIfDisposed();
            return _dataSource;
        }
    }

    public static DatabaseManager Create(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var settings = new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "estoque-service",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = MaximumPoolSize,
            Timeout = 5,
            CommandTimeout = 5,
            // The linked 5-second token remains the wall-clock deadline; do not
            // wait an additional two seconds for a cancellation acknowledgement.
            CancellationTimeout = -1,
            ConnectionIdleLifetime = 60,
            ConnectionPruningInterval = 10,
            ConnectionLifetime = 300,
            KeepAlive = 0,
            MaxAutoPrepare = 0,
            PersistSecurityInfo = false,
            IncludeErrorDetail = false,
            LogParameters = false,
        };

        var builder = new NpgsqlDataSourceBuilder(settings.ConnectionString);
        return new DatabaseManager(builder.Build());
    }

    public async ValueTask<NpgsqlConnection> OpenConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(HealthCheckTimeoutSeconds));

        try
        {
            await using var command = _dataSource.CreateCommand("SELECT 1;");
            command.CommandTimeout = HealthCheckTimeoutSeconds;
            var result = await command.ExecuteScalarAsync(timeout.Token).ConfigureAwait(false);
            return Convert.ToInt32(result) == 1;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _dataSource.DisposeAsync().ConfigureAwait(false);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
