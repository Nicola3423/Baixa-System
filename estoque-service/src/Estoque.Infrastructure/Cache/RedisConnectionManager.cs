using StackExchange.Redis;

namespace Estoque.Infrastructure.Cache;

/// <summary>
/// Cria a conexão Redis sob demanda para que um cache indisponível nunca impeça o startup do processo.
/// </summary>
public sealed class RedisConnectionManager : IAsyncDisposable
{
    private const int TempoLimiteSaudeSegundos = 3;
    private readonly Lazy<Task<ConnectionMultiplexer>> _conexao;

    public RedisConnectionManager(string stringConexao)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stringConexao);

        var opcoes = ConfigurationOptions.Parse(stringConexao);
        opcoes.AbortOnConnectFail = false;
        opcoes.ConnectRetry = 1;
        opcoes.ConnectTimeout = 3_000;
        opcoes.AsyncTimeout = 3_000;
        opcoes.ClientName = "estoque-service";

        _conexao = new Lazy<Task<ConnectionMultiplexer>>(
            () => ConnectionMultiplexer.ConnectAsync(opcoes),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task<bool> EstaSaudavelAsync(CancellationToken cancellationToken = default)
    {
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteSaudeSegundos));

        try
        {
            var conexao = await _conexao.Value.WaitAsync(tempoLimite.Token).ConfigureAwait(false);
            await conexao.GetDatabase().PingAsync().WaitAsync(tempoLimite.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception excecao) when (excecao is RedisException or TimeoutException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_conexao.IsValueCreated)
        {
            return;
        }

        try
        {
            var conexao = await _conexao.Value.ConfigureAwait(false);
            await conexao.CloseAsync().ConfigureAwait(false);
            conexao.Dispose();
        }
        catch (RedisException)
        {
            // O encerramento deve permanecer best-effort quando o Redis estiver indisponível.
        }
    }
}
