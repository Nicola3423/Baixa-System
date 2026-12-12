using System.Text.Json;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Infrastructure.Messaging;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

internal static class ImpressaoMensageriaQueries
{
    public static async Task<bool> TentarRegistrarInboxAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid mensagemId,
        string tipoEvento,
        string correlationId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO inbox_messages (message_id, consumer, event_type, correlation_id)
            VALUES ($1, $2, $3, $4)
            ON CONFLICT (message_id) DO NOTHING;
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, mensagemId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, ImpressaoSqlHelper.NomeConsumidorResultado);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, tipoEvento);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, correlationId);
        return await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public static Task EnfileirarNotaFechadaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaId,
        long numero,
        DateTimeOffset fechadaEm,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        var evento = new NotaFechadaEvento(
            notaId,
            numero,
            fechadaEm,
            correlationId,
            DateTimeOffset.UtcNow);
        return InserirOutboxAsync(
            conexao,
            transacao,
            MessagingTopology.RkNotaFechada,
            MessagingTopology.RkNotaFechada,
            notaId,
            JsonSerializer.Serialize(evento, ImpressaoSqlHelper.OpcoesJson),
            correlationId,
            traceParent,
            traceState,
            cancellationToken);
    }

    public static Task EnfileirarBaixaSolicitadaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        string chaveIdempotenciaDownstream,
        IReadOnlyList<BaixaEstoqueEventoItem> itens,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        var evento = new BaixaEstoqueSolicitadaEvento(
            notaFiscalId,
            chaveIdempotenciaDownstream,
            itens,
            correlationId,
            DateTimeOffset.UtcNow);
        return InserirOutboxAsync(
            conexao,
            transacao,
            MessagingTopology.RkBaixaSolicitada,
            MessagingTopology.RkBaixaSolicitada,
            notaFiscalId,
            JsonSerializer.Serialize(evento, ImpressaoSqlHelper.OpcoesJson),
            correlationId,
            traceParent,
            traceState,
            cancellationToken);
    }

    public static Resultado<IReadOnlyList<BaixaEstoqueEventoItem>> AgregarItensEvento(
        IReadOnlyList<ItemNota> itens)
    {
        var agregados = new List<BaixaEstoqueEventoItem>();
        foreach (var grupo in itens.GroupBy(item => item.ProdutoId))
        {
            var quantidade = grupo.Sum(item => (long)item.Quantidade);
            if (quantidade is <= 0 or > int.MaxValue)
            {
                return Resultado<IReadOnlyList<BaixaEstoqueEventoItem>>.Falha(
                    ErrosDominio.QuantidadeItemInvalida);
            }

            agregados.Add(new BaixaEstoqueEventoItem(grupo.Key, (int)quantidade));
        }

        return Resultado<IReadOnlyList<BaixaEstoqueEventoItem>>.Sucesso(agregados);
    }

    private static async Task InserirOutboxAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        string tipoEvento,
        string chaveRoteamento,
        Guid agregadoId,
        string payloadJson,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO outbox_messages (
                id,
                event_type,
                routing_key,
                aggregate_id,
                payload,
                correlation_id,
                traceparent,
                tracestate,
                status,
                attempts,
                next_attempt_at
            )
            VALUES (
                gen_random_uuid(),
                $1,
                $2,
                $3,
                CAST($4 AS jsonb),
                $5,
                $6,
                $7,
                'PENDING',
                0,
                clock_timestamp()
            );
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, tipoEvento);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveRoteamento);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, agregadoId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, payloadJson);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, correlationId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, (object?)traceParent ?? DBNull.Value);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, (object?)traceState ?? DBNull.Value);
        await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
