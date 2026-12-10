using Npgsql;

namespace Faturamento.Infrastructure.Persistence;

/// <summary>
/// Gerencia a fonte de dados Npgsql do processo e seu pool de conexões compatível com o Neon.
/// A construção não executa E/S de rede para manter a sonda de liveness independente do PostgreSQL.
/// </summary>
public sealed class DatabaseManager : IAsyncDisposable
{
    public const int TamanhoMaximoPool = 5;

    private const int TempoLimiteVerificacaoSaudeSegundos = 3;
    private readonly NpgsqlDataSource _fonteDados;
    private int _descartado;

    private DatabaseManager(NpgsqlDataSource fonteDados)
    {
        _fonteDados = fonteDados;
    }

    /// <summary>
    /// Expõe a fonte de dados singleton para integrações como a sobrecarga UseNpgsql do EF Core.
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

        var construtorStringConexao = new NpgsqlConnectionStringBuilder(stringConexao)
        {
            ApplicationName = "faturamento-service",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = TamanhoMaximoPool,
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

        var construtorFonteDados = new NpgsqlDataSourceBuilder(construtorStringConexao.ConnectionString);
        return new DatabaseManager(construtorFonteDados.Build());
    }

    public static Task<DatabaseManager> CriarAsync(
        string stringConexao,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Criar(stringConexao));

    /// <summary>
    /// Obtém uma conexão do pool. O chamador deve descartá-la para devolvê-la ao pool.
    /// </summary>
    public async ValueTask<NpgsqlConnection> AbrirConexaoAsync(
        CancellationToken cancellationToken = default)
    {
        GarantirNaoDescartado();
        return await _fonteDados.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Aguarda o PostgreSQL aceitar uma consulta simples.
    /// </summary>
    public async Task AguardarProntidaoAsync(CancellationToken cancellationToken = default)
    {
        GarantirNaoDescartado();
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteVerificacaoSaudeSegundos));

        try
        {
            await using var comando = _fonteDados.CreateCommand("SELECT 1;");
            comando.CommandTimeout = TempoLimiteVerificacaoSaudeSegundos;
            var resultado = await comando.ExecuteScalarAsync(tempoLimite.Token).ConfigureAwait(false);
            if (Convert.ToInt32(resultado) != 1)
            {
                throw new InvalidOperationException(
                    "O PostgreSQL retornou um resultado inesperado na verificação de prontidão.");
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("A verificação de prontidão do PostgreSQL excedeu o tempo limite.");
        }
    }

    /// <summary>
    /// Executa uma consulta limitada de disponibilidade. O cancelamento do chamador é propagado.
    /// </summary>
    public async Task<bool> EstaSaudavelAsync(CancellationToken cancellationToken = default)
    {
        GarantirNaoDescartado();

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteVerificacaoSaudeSegundos));

        try
        {
            await using var comando = _fonteDados.CreateCommand("SELECT 1;");
            comando.CommandTimeout = TempoLimiteVerificacaoSaudeSegundos;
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
