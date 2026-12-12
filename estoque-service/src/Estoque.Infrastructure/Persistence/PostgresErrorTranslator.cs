using Estoque.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Estoque.Infrastructure.Persistence;

internal static class PostgresErrorTranslator
{
    public const int TempoLimiteConsultaSegundos = 5;
    private const string CodigoSqlBloqueioIndisponivel = "55P03";
    private const string CodigoSqlFalhaSerializacao = "40001";
    private const string CodigoSqlDeadlockDetectado = "40P01";

    public static async Task<Resultado<T>> ExecutarComTempoLimiteAsync<T>(
        Func<CancellationToken, Task<Resultado<T>>> operacao,
        CancellationToken cancellationToken)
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
        catch (DbUpdateConcurrencyException)
        {
            return Resultado<T>.Falha(ErrosDominio.AlteracaoConcorrente);
        }
        catch (Exception excecao) when (EncontrarExcecaoPostgres(excecao) is { } postgres)
        {
            return Resultado<T>.Falha(TraduzirErroPostgres(postgres, cancellationToken));
        }
        catch (TimeoutException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException excecao) when (ContemTimeout(excecao))
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
        catch (DbUpdateException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
    }

    public static bool EhExcecaoTransitoria(Exception excecao)
    {
        if (excecao is OperationCanceledException or TimeoutException or NpgsqlException or DbUpdateException)
        {
            return true;
        }

        return EncontrarExcecaoPostgres(excecao) is { } pg &&
            pg.SqlState is PostgresErrorCodes.QueryCanceled or
                CodigoSqlBloqueioIndisponivel or
                CodigoSqlFalhaSerializacao or
                CodigoSqlDeadlockDetectado;
    }

    private static Erro TraduzirErroPostgres(
        PostgresException postgres,
        CancellationToken cancellationToken)
    {
        if (postgres.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            if (string.Equals(
                    postgres.ConstraintName,
                    "ux_produtos_codigo_ativos_covering",
                    StringComparison.Ordinal))
            {
                return ErrosDominio.CodigoProdutoDuplicado;
            }

            if (string.Equals(
                    postgres.ConstraintName,
                    "ux_idempotency_keys_scope_resource_active",
                    StringComparison.Ordinal))
            {
                return ErrosDominio.ConflitoIdempotencia;
            }

            return ErrosDominio.ViolacaoInvariantePersistencia;
        }

        if (postgres.SqlState is PostgresErrorCodes.QueryCanceled or CodigoSqlBloqueioIndisponivel)
        {
            return cancellationToken.IsCancellationRequested
                ? ErrosDominio.RequisicaoCancelada
                : ErrosDominio.TempoLimiteBanco;
        }

        if (postgres.SqlState == PostgresErrorCodes.CheckViolation)
        {
            return ErrosDominio.ViolacaoInvariantePersistencia;
        }

        return ErrosDominio.BancoIndisponivel;
    }

    private static PostgresException? EncontrarExcecaoPostgres(Exception excecao)
    {
        for (Exception? atual = excecao; atual is not null; atual = atual.InnerException)
        {
            if (atual is PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }

    private static bool ContemTimeout(Exception excecao)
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
