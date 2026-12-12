using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

internal sealed record LinhaIdempotencia(
    string HashRequisicao,
    string Status,
    Guid? RecursoId,
    bool LeaseAtivo);

internal static class IdempotenciaQueries
{
    public static async Task<LinhaIdempotencia?> CarregarIdempotenciaParaAtualizacaoAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        string escopo,
        string chaveIdempotencia,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT request_hash,
                   status,
                   resource_id,
                   COALESCE(
                       locked_until,
                       updated_at + INTERVAL '30 seconds'
                   ) > clock_timestamp() AS lease_is_active
            FROM idempotency_keys
            WHERE scope = $1
              AND idempotency_key = $2
            FOR UPDATE;
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!await leitor.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new LinhaIdempotencia(
            leitor.GetString(leitor.GetOrdinal("request_hash")),
            leitor.GetString(leitor.GetOrdinal("status")),
            leitor.IsDBNull(leitor.GetOrdinal("resource_id"))
                ? null
                : leitor.GetGuid(leitor.GetOrdinal("resource_id")),
            leitor.GetBoolean(leitor.GetOrdinal("lease_is_active")));
    }

    public static async Task ExcluirIdempotenciaExpiradaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        string escopo,
        string chaveIdempotencia,
        CancellationToken cancellationToken)
    {
        const string sql = """
            DELETE FROM idempotency_keys
            WHERE scope = $1
              AND idempotency_key = $2
              AND expires_at <= clock_timestamp();
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Resultado> ReservarChaveIdempotenciaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken)
    {
        await ExpirarReservasVencidasAsync(
            conexao,
            transacao,
            notaFiscalId,
            escopo,
            cancellationToken).ConfigureAwait(false);

        if (await PossuiReservaAtivaAsync(
                conexao,
                transacao,
                notaFiscalId,
                escopo,
                chaveIdempotencia,
                cancellationToken).ConfigureAwait(false))
        {
            return Resultado.Falha(ErrosDominio.IdempotenciaEmAndamento);
        }

        var reservada = await InserirOuReativarReservaAsync(
            conexao,
            transacao,
            notaFiscalId,
            escopo,
            chaveIdempotencia,
            hashRequisicao,
            cancellationToken).ConfigureAwait(false);
        return reservada
            ? Resultado.Sucesso()
            : Resultado.Falha(ErrosDominio.ConflitoIdempotencia);
    }

    public static async Task<bool> ConcluirReservaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        NotaFiscal nota,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'COMPLETED',
                response_status = 200,
                response_headers = jsonb_build_object(
                    'Content-Type', 'application/json'),
                response_body = jsonb_build_object(
                    'id', $5::uuid,
                    'numero', $6::bigint,
                    'status', 'FECHADA',
                    'fechadaAt', $7::timestamptz),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND idempotency_key = $2
              AND request_hash = $3
              AND resource_id = $4
              AND status = 'PROCESSING';
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, nota.Id);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, nota.Id);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Bigint, nota.Numero);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.TimestampTz, nota.FechadaEm!.Value);
        return await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public static async Task ConcluirReservasDaNotaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        LinhaNotaFiscal nota,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'COMPLETED',
                response_status = 200,
                response_headers = jsonb_build_object(
                    'Content-Type', 'application/json'),
                response_body = jsonb_build_object(
                    'id', $3::uuid,
                    'numero', $4::bigint,
                    'status', 'FECHADA',
                    'fechadaAt', $5::timestamptz),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND resource_id = $2
              AND status = 'PROCESSING';
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaUseCase.EscopoIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, nota.Id);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, nota.Id);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Bigint, nota.Numero);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.TimestampTz, nota.FechadaEm ?? DateTimeOffset.UtcNow);
        await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExpirarReservasVencidasAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        string escopo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'FAILED',
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND resource_id = $2
              AND status = 'PROCESSING'
              AND COALESCE(
                    locked_until,
                    updated_at + INTERVAL '30 seconds'
                  ) <= clock_timestamp();
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> PossuiReservaAtivaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT EXISTS (
                SELECT 1
                FROM idempotency_keys
                WHERE scope = $1
                  AND resource_id = $2
                  AND idempotency_key <> $3
                  AND status = 'PROCESSING'
            );
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        return await comando.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    private static async Task<bool> InserirOuReativarReservaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO idempotency_keys (
                scope,
                idempotency_key,
                request_hash,
                status,
                resource_id,
                locked_until,
                expires_at
            )
            VALUES (
                $1,
                $2,
                $3,
                'PROCESSING',
                $4,
                clock_timestamp() + INTERVAL '30 seconds',
                clock_timestamp() + INTERVAL '24 hours'
            )
            ON CONFLICT (scope, idempotency_key)
            DO UPDATE
            SET status = 'PROCESSING',
                response_status = NULL,
                response_headers = NULL,
                response_body = NULL,
                resource_id = EXCLUDED.resource_id,
                locked_until = EXCLUDED.locked_until,
                updated_at = clock_timestamp(),
                expires_at = GREATEST(
                    idempotency_keys.expires_at,
                    EXCLUDED.expires_at
                )
            WHERE idempotency_keys.request_hash = EXCLUDED.request_hash
              AND idempotency_keys.resource_id = EXCLUDED.resource_id
              AND idempotency_keys.status = 'FAILED'
            RETURNING idempotency_key;
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        return await comando.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string;
    }
}
