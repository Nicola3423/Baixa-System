using Npgsql;

namespace Estoque.Infrastructure.Persistence;

/// <summary>
/// Gerencia o NpgsqlDataSource singleton e seu pool compatível com Neon.
/// A construção não executa I/O de rede, mantendo o liveness independente do PostgreSQL.
/// </summary>
public sealed class DatabaseManager : IAsyncDisposable
{
    public const int TamanhoMaximoPool = 5;

    private const int TempoLimiteSaudeSegundos = 3;
    private readonly NpgsqlDataSource _fonteDados;
    private int _descartado;

    private DatabaseManager(NpgsqlDataSource fonteDados)
    {
        _fonteDados = fonteDados;
    }

    /// <summary>
    /// Expõe a fonte de dados do processo ao EF Core sem criar um segundo pool.
    /// </summary>
    public NpgsqlDataSource FonteDados
    {
        get
        {
            GarantirNaoDescartado();
            return _fonteDados;
        }
    }

    public static DatabaseManager Criar(string stringConexao)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stringConexao);

        var configuracao = new NpgsqlConnectionStringBuilder(stringConexao)
        {
            ApplicationName = "estoque-service",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = TamanhoMaximoPool,
            Timeout = 5,
            CommandTimeout = 5,
            // O token vinculado de 5 segundos segue como prazo limite; não espera
            // dois segundos extras pela confirmação de cancelamento.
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

        var construtor = new NpgsqlDataSourceBuilder(configuracao.ConnectionString);
        return new DatabaseManager(construtor.Build());
    }

    public async ValueTask<NpgsqlConnection> AbrirConexaoAsync(
        CancellationToken cancellationToken = default)
    {
        GarantirNaoDescartado();
        return await _fonteDados.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> EstaSaudavelAsync(CancellationToken cancellationToken = default)
    {
        GarantirNaoDescartado();

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteSaudeSegundos));

        try
        {
            await using var comando = _fonteDados.CreateCommand("SELECT 1;");
            comando.CommandTimeout = TempoLimiteSaudeSegundos;
            var resultado = await comando.ExecuteScalarAsync(tempoLimite.Token).ConfigureAwait(false);
            return Convert.ToInt32(resultado) == 1;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception excecao) when (excecao is NpgsqlException or TimeoutException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _descartado, 1) != 0)
        {
            return;
        }

        await _fonteDados.DisposeAsync().ConfigureAwait(false);
    }

    private void GarantirNaoDescartado()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _descartado) != 0, this);
    }
}
