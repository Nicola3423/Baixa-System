using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

internal sealed record LinhaNotaFiscal(
    Guid Id,
    long Numero,
    string Status,
    DateTimeOffset CriadoEm,
    DateTimeOffset AtualizadoEm,
    DateTimeOffset? FechadaEm);

internal static class NotaQueries
{
    public static async Task<Resultado<LinhaNotaFiscal>> CarregarNotaParaAtualizacaoAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, numero, status, created_at, updated_at, fechada_at
            FROM notas_fiscais
            WHERE id = $1
            FOR UPDATE;
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await leitor.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Resultado<LinhaNotaFiscal>.Sucesso(MapearLinhaNota(leitor))
            : Resultado<LinhaNotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);
    }

    public static async Task<Resultado<NotaFiscal>> CarregarEValidarNotaAbertaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        LinhaNotaFiscal linhaNota,
        CancellationToken cancellationToken)
    {
        if (!StatusNFStorage.TentarInterpretar(linhaNota.Status, out var statusNota))
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        if (statusNota != StatusNF.Aberta)
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoAberta);
        }

        var nota = await CarregarNotaComItensAsync(
            conexao,
            transacao,
            linhaNota,
            cancellationToken).ConfigureAwait(false);
        if (nota.EhFalha)
        {
            return nota;
        }

        var imprimivel = nota.Valor!.ValidarParaImpressao();
        return imprimivel.EhFalha
            ? Resultado<NotaFiscal>.Falha(imprimivel.Erro)
            : nota;
    }

    public static async Task<Resultado<NotaFiscal>> CarregarNotaComItensAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        LinhaNotaFiscal nota,
        CancellationToken cancellationToken)
    {
        var itens = await CarregarItensAsync(
            conexao,
            transacao,
            nota.Id,
            cancellationToken).ConfigureAwait(false);
        return itens.EhSucesso
            ? RestaurarNota(nota, itens.Valor!)
            : Resultado<NotaFiscal>.Falha(itens.Erro);
    }

    public static async Task<Resultado<IReadOnlyList<ItemNota>>> CarregarItensAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id,
                   nota_fiscal_id,
                   produto_id,
                   produto_codigo,
                   produto_descricao,
                   quantidade,
                   created_at
            FROM itens_nota_fiscal
            WHERE nota_fiscal_id = $1
            ORDER BY id;
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        var itens = new List<ItemNota>();
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        while (await leitor.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var item = ItemNota.Restaurar(
                leitor.GetGuid(leitor.GetOrdinal("id")),
                leitor.GetGuid(leitor.GetOrdinal("nota_fiscal_id")),
                leitor.GetGuid(leitor.GetOrdinal("produto_id")),
                leitor.GetString(leitor.GetOrdinal("produto_codigo")),
                leitor.GetString(leitor.GetOrdinal("produto_descricao")),
                leitor.GetInt32(leitor.GetOrdinal("quantidade")),
                leitor.GetFieldValue<DateTimeOffset>(leitor.GetOrdinal("created_at")));
            if (item.EhFalha)
            {
                return Resultado<IReadOnlyList<ItemNota>>.Falha(
                    ErrosDominio.ViolacaoInvariantePersistencia);
            }

            itens.Add(item.Valor!);
        }

        return Resultado<IReadOnlyList<ItemNota>>.Sucesso(itens);
    }

    public static async Task<LinhaNotaFiscal?> FecharNotaAsync(
        NpgsqlConnection conexao,
        NpgsqlTransaction transacao,
        Guid notaFiscalId,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE notas_fiscais
            SET status = 'FECHADA',
                fechada_at = clock_timestamp(),
                updated_at = clock_timestamp()
            WHERE id = $1
              AND status = 'ABERTA'
            RETURNING id, numero, status, created_at, updated_at, fechada_at;
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await leitor.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? MapearLinhaNota(leitor)
            : null;
    }

    public static Resultado<NotaFiscal> RestaurarNota(
        LinhaNotaFiscal linha,
        IReadOnlyList<ItemNota> itens)
    {
        if (!StatusNFStorage.TentarInterpretar(linha.Status, out var status))
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        var nota = NotaFiscal.Restaurar(
            linha.Id,
            linha.Numero,
            status,
            itens,
            linha.CriadoEm,
            linha.AtualizadoEm,
            linha.FechadaEm);
        return nota.EhSucesso
            ? nota
            : Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
    }

    private static LinhaNotaFiscal MapearLinhaNota(NpgsqlDataReader leitor) => new(
        leitor.GetGuid(leitor.GetOrdinal("id")),
        leitor.GetInt64(leitor.GetOrdinal("numero")),
        leitor.GetString(leitor.GetOrdinal("status")),
        leitor.GetFieldValue<DateTimeOffset>(leitor.GetOrdinal("created_at")),
        leitor.GetFieldValue<DateTimeOffset>(leitor.GetOrdinal("updated_at")),
        leitor.IsDBNull(leitor.GetOrdinal("fechada_at"))
            ? null
            : leitor.GetFieldValue<DateTimeOffset>(leitor.GetOrdinal("fechada_at")));
}
