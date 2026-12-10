using System.Data;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

/// <summary>
/// Repositório especializado para controle de concorrência e idempotência atômica de 2 fases.
/// Utiliza ADO.NET (Npgsql) direto para controle fino de locks (FOR UPDATE), tratamento de estados
/// de concorrência PostgreSQL (55P03, 40001, 40P01) e alta performance sem overhead do Change Tracker do EF.
/// </summary>
public sealed class NpgsqlImpressaoRepository : IImpressaoRepository
{
    private const int TempoLimiteConsultaSegundos = 5;
    private const string StatusProcessando = "PROCESSING";
    private const string StatusConcluido = "COMPLETED";
    private const string StatusFalha = "FAILED";
    private const string IndiceRecursoEmProcessamento =
        "ux_idempotency_keys_processing_resource";
    private const string CodigoSqlBloqueioIndisponivel = "55P03";
    private const string CodigoSqlFalhaSerializacao = "40001";
    private const string CodigoSqlDeadlockDetectado = "40P01";

    private readonly DatabaseManager _bancoDados;

    public NpgsqlImpressaoRepository(DatabaseManager bancoDados)
    {
        _bancoDados = bancoDados;
    }

    public Task<Resultado<ImpressaoReserva>> TentarReservarAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        await using var conexao =
            await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var transacao = await conexao.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            tokenLimite).ConfigureAwait(false);

        var linhaNota = await CarregarNotaParaAtualizacaoAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (linhaNota.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(linhaNota.Erro);
        }

        await ExcluirIdempotenciaExpiradaAsync(
            conexao,
            transacao,
            escopo,
            chaveIdempotencia,
            tokenLimite).ConfigureAwait(false);

        var idempotencia = await CarregarIdempotenciaParaAtualizacaoAsync(
            conexao,
            transacao,
            escopo,
            chaveIdempotencia,
            tokenLimite).ConfigureAwait(false);
        if (idempotencia is not null)
        {
            if (!string.Equals(idempotencia.HashRequisicao, hashRequisicao, StringComparison.Ordinal) ||
                idempotencia.RecursoId != notaFiscalId)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ConflitoIdempotencia);
            }

            if (string.Equals(idempotencia.Status, StatusConcluido, StringComparison.Ordinal))
            {
                var notaReexecutada = await CarregarNotaComItensAsync(
                    conexao,
                    transacao,
                    linhaNota.Valor!,
                    tokenLimite).ConfigureAwait(false);
                if (notaReexecutada.EhFalha || notaReexecutada.Valor!.Status != StatusNF.Fechada)
                {
                    await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                    return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
                }

                await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<ImpressaoReserva>.Sucesso(
                    new ImpressaoReserva(notaReexecutada.Valor, Reexecutado: true));
            }

            if (string.Equals(idempotencia.Status, StatusProcessando, StringComparison.Ordinal) &&
                idempotencia.LeaseAtivo)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<ImpressaoReserva>.Falha(ErrosDominio.IdempotenciaEmAndamento);
            }

            if (!string.Equals(idempotencia.Status, StatusFalha, StringComparison.Ordinal) &&
                !string.Equals(idempotencia.Status, StatusProcessando, StringComparison.Ordinal))
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
            }
        }

        if (!StatusNFStorage.TentarInterpretar(linhaNota.Valor!.Status, out var statusNota))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        if (statusNota != StatusNF.Aberta)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.NotaNaoAberta);
        }

        var nota = await CarregarNotaComItensAsync(
            conexao,
            transacao,
            linhaNota.Valor,
            tokenLimite).ConfigureAwait(false);
        if (nota.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(nota.Erro);
        }

        var imprimivel = nota.Valor!.ValidarParaImpressao();
        if (imprimivel.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(imprimivel.Erro);
        }

        await ExpirarReservasVencidasAsync(
            conexao,
            transacao,
            notaFiscalId,
            escopo,
            tokenLimite).ConfigureAwait(false);

        if (await PossuiReservaAtivaAsync(
                conexao,
                transacao,
                notaFiscalId,
                escopo,
                chaveIdempotencia,
                tokenLimite).ConfigureAwait(false))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.IdempotenciaEmAndamento);
        }

        var reservada = await InserirOuReativarReservaAsync(
            conexao,
            transacao,
            notaFiscalId,
            escopo,
            chaveIdempotencia,
            hashRequisicao,
            tokenLimite).ConfigureAwait(false);
        if (!reservada)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ConflitoIdempotencia);
        }

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<ImpressaoReserva>.Sucesso(new ImpressaoReserva(nota.Valor, Reexecutado: false));
    }, cancellationToken);

    public Task<Resultado<NotaFiscal>> ConcluirAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        await using var conexao =
            await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var transacao = await conexao.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            tokenLimite).ConfigureAwait(false);

        var linhaNota = await CarregarNotaParaAtualizacaoAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (linhaNota.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(linhaNota.Erro);
        }

        var idempotencia = await CarregarIdempotenciaParaAtualizacaoAsync(
            conexao,
            transacao,
            escopo,
            chaveIdempotencia,
            tokenLimite).ConfigureAwait(false);
        if (idempotencia is null)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
        }

        if (!string.Equals(idempotencia.HashRequisicao, hashRequisicao, StringComparison.Ordinal) ||
            idempotencia.RecursoId != notaFiscalId)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ConflitoIdempotencia);
        }

        if (string.Equals(idempotencia.Status, StatusConcluido, StringComparison.Ordinal))
        {
            var reexecutada = await CarregarNotaComItensAsync(
                conexao,
                transacao,
                linhaNota.Valor!,
                tokenLimite).ConfigureAwait(false);
            if (reexecutada.EhFalha || reexecutada.Valor!.Status != StatusNF.Fechada)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
            }

            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return reexecutada;
        }

        if (!string.Equals(idempotencia.Status, StatusProcessando, StringComparison.Ordinal))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
        }

        if (!StatusNFStorage.TentarInterpretar(linhaNota.Valor!.Status, out var statusAtual))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        if (statusAtual != StatusNF.Aberta)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.AlteracaoConcorrenteNota);
        }

        var itens = await CarregarItensAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (itens.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(itens.Erro);
        }

        var linhaFechada = await FecharNotaAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (linhaFechada is null)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.AlteracaoConcorrenteNota);
        }

        var notaFechada = RestaurarNota(linhaFechada, itens.Valor!);
        if (notaFechada.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return notaFechada;
        }

        if (!await ConcluirReservaAsync(
                conexao,
                transacao,
                notaFechada.Valor!,
                escopo,
                chaveIdempotencia,
                hashRequisicao,
                tokenLimite).ConfigureAwait(false))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
        }

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return notaFechada;
    }, cancellationToken);

    public Task<Resultado> RegistrarFalhaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        Erro motivo,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        const string sql = """
            UPDATE idempotency_keys
            SET status = 'FAILED',
                response_status = $5,
                response_headers = jsonb_build_object(
                    'Content-Type', 'application/problem+json'),
                response_body = jsonb_build_object(
                    'errorCode', $6::text,
                    'message', $7::text),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND idempotency_key = $2
              AND request_hash = $3
              AND resource_id = $4
              AND status = 'PROCESSING';
            """;

        await using var conexao =
            await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var comando = CriarComando(sql, conexao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        AdicionarParametro(comando, NpgsqlDbType.Smallint, ObterStatusResposta(motivo.Tipo));
        AdicionarParametro(comando, NpgsqlDbType.Text, motivo.Codigo);
        AdicionarParametro(comando, NpgsqlDbType.Text, motivo.Mensagem);

        var afetadas = await comando.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);
        return afetadas == 1
            ? Resultado.Sucesso()
            : Resultado.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
    }, cancellationToken);

    public Task<Resultado> LiberarReservaParaRetentativaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        const string sql = """
            UPDATE idempotency_keys
            SET locked_until = clock_timestamp(),
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND idempotency_key = $2
              AND request_hash = $3
              AND resource_id = $4
              AND status = 'PROCESSING';
            """;

        await using var conexao =
            await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var comando = CriarComando(sql, conexao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);

        var afetadas = await comando.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);
        return afetadas == 1
            ? Resultado.Sucesso()
            : Resultado.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
    }, cancellationToken);

    private static async Task<Resultado<LinhaNotaFiscal>> CarregarNotaParaAtualizacaoAsync(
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await leitor.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Resultado<LinhaNotaFiscal>.Sucesso(MapearLinhaNota(leitor))
            : Resultado<LinhaNotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);
    }

    private static async Task<LinhaIdempotencia?> CarregarIdempotenciaParaAtualizacaoAsync(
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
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

    private static async Task ExcluirIdempotenciaExpiradaAsync(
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Resultado<NotaFiscal>> CarregarNotaComItensAsync(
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

    private static async Task<Resultado<IReadOnlyList<ItemNota>>> CarregarItensAsync(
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        return await comando.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string;
    }

    private static async Task<LinhaNotaFiscal?> FecharNotaAsync(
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        await using var leitor = await comando.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await leitor.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? MapearLinhaNota(leitor)
            : null;
    }

    private static async Task<bool> ConcluirReservaAsync(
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

        await using var comando = CriarComando(sql, conexao, transacao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, nota.Id);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, nota.Id);
        AdicionarParametro(comando, NpgsqlDbType.Bigint, nota.Numero);
        AdicionarParametro(comando, NpgsqlDbType.TimestampTz, nota.FechadaEm!.Value);
        return await comando.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static Resultado<NotaFiscal> RestaurarNota(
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

    private static NpgsqlCommand CriarComando(
        string sql,
        NpgsqlConnection conexao,
        NpgsqlTransaction? transacao = null) =>
        new(sql, conexao, transacao)
        {
            CommandTimeout = TempoLimiteConsultaSegundos,
        };

    private static void AdicionarParametro(NpgsqlCommand comando, NpgsqlDbType tipo, object valor)
    {
        var parametro = comando.CreateParameter();
        parametro.NpgsqlDbType = tipo;
        parametro.Value = valor;
        comando.Parameters.Add(parametro);
    }

    private static short ObterStatusResposta(TipoErro tipo) => tipo switch
    {
        TipoErro.Validacao => 400,
        TipoErro.NaoEncontrado => 404,
        TipoErro.Conflito => 409,
        TipoErro.SaldoInsuficiente => 422,
        TipoErro.DependenciaIndisponivel or TipoErro.TempoLimiteDependencia => 503,
        TipoErro.Cancelado => 408,
        _ => 500,
    };

    private static async Task<Resultado<T>> ExecutarAsync<T>(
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
        catch (PostgresException excecao) when (
            excecao.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                excecao.ConstraintName,
                IndiceRecursoEmProcessamento,
                StringComparison.Ordinal))
        {
            return Resultado<T>.Falha(ErrosDominio.IdempotenciaEmAndamento);
        }
        catch (PostgresException excecao) when (
            excecao.SqlState is CodigoSqlBloqueioIndisponivel or
                CodigoSqlFalhaSerializacao or
                CodigoSqlDeadlockDetectado)
        {
            return Resultado<T>.Falha(ErrosDominio.AlteracaoConcorrenteNota);
        }
        catch (PostgresException excecao) when (
            excecao.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            return Resultado<T>.Falha(
                cancellationToken.IsCancellationRequested
                    ? ErrosDominio.RequisicaoCancelada
                    : ErrosDominio.TempoLimiteBanco);
        }
        catch (PostgresException)
        {
            return Resultado<T>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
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
        catch (Exception)
        {
            return Resultado<T>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }
    }

    private static async Task<Resultado> ExecutarAsync(
        Func<CancellationToken, Task<Resultado>> operacao,
        CancellationToken cancellationToken)
    {
        var resultado = await ExecutarAsync(async token =>
        {
            var naoGenerico = await operacao(token).ConfigureAwait(false);
            return naoGenerico.EhSucesso
                ? Resultado<bool>.Sucesso(true)
                : Resultado<bool>.Falha(naoGenerico.Erro);
        }, cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso ? Resultado.Sucesso() : Resultado.Falha(resultado.Erro);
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

    private sealed record LinhaNotaFiscal(
        Guid Id,
        long Numero,
        string Status,
        DateTimeOffset CriadoEm,
        DateTimeOffset AtualizadoEm,
        DateTimeOffset? FechadaEm);

    private sealed record LinhaIdempotencia(
        string HashRequisicao,
        string Status,
        Guid? RecursoId,
        bool LeaseAtivo);
}
