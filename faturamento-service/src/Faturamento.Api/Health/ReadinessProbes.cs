using Faturamento.Infrastructure.Persistence;
using StackExchange.Redis;

namespace Faturamento.Api.Health;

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

public sealed class RedisReadinessProbe : IRedisReadinessProbe, IAsyncDisposable
{
    private readonly ConfigurationOptions _opcoes;
    private readonly object _sincronizacao = new();
    private Task<ConnectionMultiplexer>? _tarefaConexao;

    public RedisReadinessProbe(string stringConexao)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stringConexao);
        _opcoes = ConfigurationOptions.Parse(stringConexao);
        _opcoes.AbortOnConnectFail = false;
        _opcoes.ConnectTimeout = 3_000;
        _opcoes.AsyncTimeout = 3_000;
    }

    public async Task<bool> VerificarAsync(CancellationToken cancellationToken)
    {
        try
        {
            var conexao = await ObterConexaoAsync(cancellationToken).ConfigureAwait(false);
            var latencia = await conexao.GetDatabase().PingAsync()
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            return latencia >= TimeSpan.Zero;
        }
        catch (Exception excecao) when (
            excecao is RedisException or TimeoutException or OperationCanceledException)
        {
            ReiniciarConexaoComFalha();
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task<ConnectionMultiplexer>? tarefaConexao;
        lock (_sincronizacao)
        {
            tarefaConexao = _tarefaConexao;
            _tarefaConexao = null;
        }

        if (tarefaConexao is null)
        {
            return;
        }

        try
        {
            var conexao = await tarefaConexao.ConfigureAwait(false);
            await conexao.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception excecao) when (excecao is RedisException or TimeoutException)
        {
            // Uma conexão que nunca foi concluída com sucesso não possui recursos para descartar.
        }
    }

    private Task<ConnectionMultiplexer> ObterTarefaConexao()
    {
        lock (_sincronizacao)
        {
            return _tarefaConexao ??= ConnectionMultiplexer.ConnectAsync(_opcoes);
        }
    }

    private async Task<ConnectionMultiplexer> ObterConexaoAsync(
        CancellationToken cancellationToken) =>
        await ObterTarefaConexao().WaitAsync(cancellationToken).ConfigureAwait(false);

    private void ReiniciarConexaoComFalha()
    {
        lock (_sincronizacao)
        {
            if (_tarefaConexao?.IsFaulted == true || _tarefaConexao?.IsCanceled == true)
            {
                _tarefaConexao = null;
            }
        }
    }
}
