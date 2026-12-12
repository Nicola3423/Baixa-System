using Faturamento.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Faturamento.Infrastructure.Persistence;

internal static class PostgresErrorTranslator
{
    public const int TempoLimiteConsultaSegundos = 5;
    private const string IndiceRecursoEmProcessamento = "ux_idempotency_keys_processing_resource";
    private const string CodigoSqlBloqueioIndisponivel = "55P03";
    private const string CodigoSqlFalhaSerializacao = "40001";
    private const string CodigoSqlDeadlockDetectado = "40P01";

    public static async Task<Resultado<T>> ExecutarComTempoLimiteAsync<T>(
        Func<CancellationToken, Task<Resultado<T>>> operacao,
        CancellationToken cancellationToken,
        bool capturarExcecaoDesconhecida = false)
    {
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));

        try
        {
            return await operacao(tempoLimite.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Resultado<T>.Falha(ErrosDominio.RequisicaoCancelada);
        }
        catch (OperationCanceledException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (PostgresException excecao)
        {
            return Resultado<T>.Falha(TraduzirErroPostgres(excecao, cancellationToken));
        }
        catch (DbUpdateException excecao) when (excecao.InnerException is PostgresException postgres)
        {
            return Resultado<T>.Falha(TraduzirErroPostgres(postgres, cancellationToken));
        }
        catch (TimeoutException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException) when (cancellationToken.IsCancellationRequested)
        {
            return Resultado<T>.Falha(ErrosDominio.RequisicaoCancelada);
        }
        catch (NpgsqlException excecao) when (ContemTempoLimite(excecao))
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
        catch (Exception) when (capturarExcecaoDesconhecida)
        {
            return Resultado<T>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }
    }

    public static async Task<Resultado> ExecutarComTempoLimiteAsync(
        Func<CancellationToken, Task<Resultado>> operacao,
        CancellationToken cancellationToken,
        bool capturarExcecaoDesconhecida = false)
    {
        var encapsulado = await ExecutarComTempoLimiteAsync(async token =>
        {
            var resultado = await operacao(token).ConfigureAwait(false);
            return resultado.EhSucesso
                ? Resultado<bool>.Sucesso(true)
                : Resultado<bool>.Falha(resultado.Erro);
        }, cancellationToken, capturarExcecaoDesconhecida).ConfigureAwait(false);

        return encapsulado.EhSucesso ? Resultado.Sucesso() : Resultado.Falha(encapsulado.Erro);
    }

    private static Erro TraduzirErroPostgres(
        PostgresException excecao,
        CancellationToken cancellationToken)
    {
        if (excecao.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                excecao.ConstraintName,
                IndiceRecursoEmProcessamento,
                StringComparison.Ordinal))
        {
            return ErrosDominio.IdempotenciaEmAndamento;
        }

        if (excecao.SqlState is CodigoSqlBloqueioIndisponivel or
            CodigoSqlFalhaSerializacao or
            CodigoSqlDeadlockDetectado)
        {
            return ErrosDominio.AlteracaoConcorrenteNota;
        }

        if (excecao.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            return cancellationToken.IsCancellationRequested
                ? ErrosDominio.RequisicaoCancelada
                : ErrosDominio.TempoLimiteBanco;
        }

        return ErrosDominio.ViolacaoInvariantePersistencia;
    }

    private static bool ContemTempoLimite(Exception excecao)
    {
        for (Exception? atual = excecao; atual is not null; atual = atual.InnerException)
        {
            if (atual is TimeoutException)
            {
                return true;
            }
        }

        return false;
    }
}
