using Npgsql;

namespace Faturamento.Infrastructure.Persistence;

/// <summary>
/// Owns the process-wide Npgsql data source and its Neon-friendly connection pool.
/// Construction performs no network I/O so liveness is independent from PostgreSQL.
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
    /// Exposes the singleton data source for integrations such as EF Core's UseNpgsql overload.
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

        var connectionStringBuilder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "faturamento-service",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = MaximumPoolSize,
            Timeout = 5,
            CommandTimeout = 5,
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

        var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionStringBuilder.ConnectionString);
        return new DatabaseManager(dataSourceBuilder.Build());
    }

    public static Task<DatabaseManager> CreateAsync(
        string connectionString,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Create(connectionString));

    /// <summary>
    /// Borrows a connection from the pool. The caller must dispose it to return it to the pool.
    /// </summary>
    public async ValueTask<NpgsqlConnection> OpenConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for PostgreSQL to accept a simple query.
    /// </summary>
    public async Task WaitUntilReadyAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(HealthCheckTimeoutSeconds));

        try
        {
            await using var command = _dataSource.CreateCommand("SELECT 1;");
            command.CommandTimeout = HealthCheckTimeoutSeconds;
            var result = await command.ExecuteScalarAsync(timeout.Token).ConfigureAwait(false);
            if (Convert.ToInt32(result) != 1)
            {
                throw new InvalidOperationException(
                    "PostgreSQL returned an unexpected readiness result.");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("PostgreSQL readiness check timed out.");
        }
    }

    /// <summary>
    /// Executes a bounded liveness query. Caller cancellation is propagated.
    /// </summary>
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
