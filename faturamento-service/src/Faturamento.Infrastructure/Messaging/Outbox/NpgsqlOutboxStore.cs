using Faturamento.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Messaging;

public sealed class NpgsqlOutboxStore : IOutboxStore
{
    private const int TempoLimiteConsultaSegundos = 5;
    private readonly DatabaseManager _bancoDados;

    public NpgsqlOutboxStore(DatabaseManager bancoDados)
    {
        ArgumentNullException.ThrowIfNull(bancoDados);
        _bancoDados = bancoDados;
    }

    public async Task<IReadOnlyList<OutboxMensagemPendente>> ReservarLotePendenteAsync(
        int limite,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH selecionadas AS (
                SELECT id
                FROM outbox_messages
                WHERE status = 'PENDING'
                  AND next_attempt_at <= clock_timestamp()
                ORDER BY next_attempt_at, created_at
                LIMIT $1
                FOR UPDATE SKIP LOCKED
            )
            UPDATE outbox_messages AS o
            SET next_attempt_at = clock_timestamp() + INTERVAL '30 seconds'
            FROM selecionadas AS s
            WHERE o.id = s.id
            RETURNING o.id,
                      o.event_type,
                      o.routing_key,
                      o.aggregate_id,
                      o.payload::text AS payload,
                      o.correlation_id,
                      o.traceparent,
                      o.tracestate,
                      o.attempts,
                      o.created_at;
            """;

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tempoLimite.Token)
            .ConfigureAwait(false);
        await using var comando = new NpgsqlCommand(sql, conexao)
        {
            CommandTimeout = TempoLimiteConsultaSegundos,
        };
        comando.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = limite });

        var mensagens = new List<OutboxMensagemPendente>();
        await using var leitor = await comando.ExecuteReaderAsync(tempoLimite.Token)
            .ConfigureAwait(false);
        while (await leitor.ReadAsync(tempoLimite.Token).ConfigureAwait(false))
        {
            mensagens.Add(new OutboxMensagemPendente(
                leitor.GetGuid(0),
                leitor.GetString(1),
                leitor.GetString(2),
                leitor.GetGuid(3),
                leitor.GetString(4),
                leitor.GetString(5),
                leitor.IsDBNull(6) ? null : leitor.GetString(6),
                leitor.IsDBNull(7) ? null : leitor.GetString(7),
                leitor.GetInt32(8),
                leitor.GetFieldValue<DateTimeOffset>(9)));
        }

        return mensagens;
    }

    public async Task MarcarPublicadoAsync(Guid mensagemId, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE outbox_messages
            SET status = 'PUBLISHED',
                published_at = clock_timestamp(),
                last_error = NULL
            WHERE id = $1;
            """;

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tempoLimite.Token)
            .ConfigureAwait(false);
        await using var comando = new NpgsqlCommand(sql, conexao)
        {
            CommandTimeout = TempoLimiteConsultaSegundos,
        };
        comando.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = mensagemId });
        await comando.ExecuteNonQueryAsync(tempoLimite.Token).ConfigureAwait(false);
    }

    public async Task RegistrarFalhaPublicacaoAsync(
        Guid mensagemId,
        int novaContagemTentativas,
        TimeSpan atraso,
        string erro,
        bool marcarFalhaDefinitiva,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE outbox_messages
            SET status = $2,
                attempts = $3,
                next_attempt_at = clock_timestamp() + ($4 * INTERVAL '1 millisecond'),
                last_error = $5
            WHERE id = $1;
            """;

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tempoLimite.Token)
            .ConfigureAwait(false);
        await using var comando = new NpgsqlCommand(sql, conexao)
        {
            CommandTimeout = TempoLimiteConsultaSegundos,
        };
        comando.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = mensagemId });
        comando.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Varchar,
            Value = marcarFalhaDefinitiva ? "FAILED" : "PENDING",
        });
        comando.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Integer,
            Value = novaContagemTentativas,
        });
        comando.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Double,
            Value = Math.Max(0, atraso.TotalMilliseconds),
        });
        comando.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Text,
            Value = erro.Length > 500 ? erro[..500] : erro,
        });
        await comando.ExecuteNonQueryAsync(tempoLimite.Token).ConfigureAwait(false);
    }

    public async Task<long> ContarPendentesAsync(CancellationToken cancellationToken)
    {
        const string sql = "SELECT COUNT(*) FROM outbox_messages WHERE status = 'PENDING';";

        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tempoLimite.Token)
            .ConfigureAwait(false);
        await using var comando = new NpgsqlCommand(sql, conexao)
        {
            CommandTimeout = TempoLimiteConsultaSegundos,
        };
        var resultado = await comando.ExecuteScalarAsync(tempoLimite.Token).ConfigureAwait(false);
        return resultado is long total ? total : 0;
    }
}
