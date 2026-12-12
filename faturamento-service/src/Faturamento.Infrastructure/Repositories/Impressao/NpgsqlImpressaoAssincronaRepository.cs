using System.Data;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Messaging;
using Faturamento.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

/// <summary>
/// Repositório ADO.NET (Npgsql) para a Saga 100% assíncrona de impressão via Outbox/Inbox e eventos RabbitMQ.
/// </summary>
public sealed class NpgsqlImpressaoAssincronaRepository : IImpressaoAssincronaRepository
{
    private readonly DatabaseManager _bancoDados;

    public NpgsqlImpressaoAssincronaRepository(DatabaseManager bancoDados)
    {
        _bancoDados = bancoDados;
    }

    public Task<Resultado<ImpressaoAssincronaReserva>> SolicitarImpressaoAssincronaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        string chaveIdempotenciaDownstream,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var transacao = await conexao.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            tokenLimite).ConfigureAwait(false);

        var linhaNota = await NotaQueries.CarregarNotaParaAtualizacaoAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (linhaNota.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Falha(linhaNota.Erro);
        }

        await IdempotenciaQueries.ExcluirIdempotenciaExpiradaAsync(
            conexao,
            transacao,
            escopo,
            chaveIdempotencia,
            tokenLimite).ConfigureAwait(false);

        var idempotencia = await IdempotenciaQueries.CarregarIdempotenciaParaAtualizacaoAsync(
            conexao,
            transacao,
            escopo,
            chaveIdempotencia,
            tokenLimite).ConfigureAwait(false);
        if (idempotencia is not null)
        {
            var decisaoExistente = await AvaliarIdempotenciaAssincronaAsync(
                transacao,
                linhaNota.Valor!,
                idempotencia,
                notaFiscalId,
                hashRequisicao,
                tokenLimite).ConfigureAwait(false);
            if (decisaoExistente.HasValue)
            {
                return decisaoExistente.Value;
            }
        }

        var nota = await NotaQueries.CarregarEValidarNotaAbertaAsync(
            conexao,
            transacao,
            linhaNota.Valor!,
            tokenLimite).ConfigureAwait(false);
        if (nota.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Falha(nota.Erro);
        }

        var itensAgregados = ImpressaoMensageriaQueries.AgregarItensEvento(nota.Valor!.Itens);
        if (itensAgregados.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Falha(itensAgregados.Erro);
        }

        var reserva = await IdempotenciaQueries.ReservarChaveIdempotenciaAsync(
            conexao,
            transacao,
            notaFiscalId,
            escopo,
            chaveIdempotencia,
            hashRequisicao,
            tokenLimite).ConfigureAwait(false);
        if (reserva.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Falha(reserva.Erro);
        }

        await ImpressaoMensageriaQueries.EnfileirarBaixaSolicitadaAsync(
            conexao,
            transacao,
            notaFiscalId,
            chaveIdempotenciaDownstream,
            itensAgregados.Valor!,
            correlationId,
            traceParent,
            traceState,
            tokenLimite).ConfigureAwait(false);

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<ImpressaoAssincronaReserva>.Sucesso(new ImpressaoAssincronaReserva(
            nota.Valor.Id,
            nota.Valor.Numero,
            "PROCESSANDO",
            null,
            Reexecutado: false));
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado<StatusImpressaoNotaDto>> ObterStatusImpressaoAsync(
        Guid notaFiscalId,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        const string sql = """
            SELECT nf.id,
                   nf.numero,
                   nf.status AS nota_status,
                   nf.fechada_at,
                   ik.status AS claim_status,
                   ik.response_body ->> 'errorCode' AS error_code,
                   ik.response_body ->> 'message' AS error_message
            FROM notas_fiscais AS nf
            LEFT JOIN LATERAL (
                SELECT status, response_body
                FROM idempotency_keys
                WHERE scope = $2
                  AND resource_id = nf.id
                ORDER BY updated_at DESC
                LIMIT 1
            ) AS ik ON true
            WHERE nf.id = $1;
            """;

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaAsyncUseCase.EscopoIdempotencia);

        await using var leitor = await comando.ExecuteReaderAsync(tokenLimite).ConfigureAwait(false);
        if (!await leitor.ReadAsync(tokenLimite).ConfigureAwait(false))
        {
            return Resultado<StatusImpressaoNotaDto>.Falha(ErrosDominio.NotaNaoEncontrada);
        }

        var id = leitor.GetGuid(leitor.GetOrdinal("id"));
        var numero = leitor.GetInt64(leitor.GetOrdinal("numero"));
        var notaStatus = leitor.GetString(leitor.GetOrdinal("nota_status"));
        var fechadaEm = leitor.IsDBNull(leitor.GetOrdinal("fechada_at"))
            ? (DateTimeOffset?)null
            : leitor.GetFieldValue<DateTimeOffset>(leitor.GetOrdinal("fechada_at"));
        var claimStatus = leitor.IsDBNull(leitor.GetOrdinal("claim_status"))
            ? null
            : leitor.GetString(leitor.GetOrdinal("claim_status"));
        var erroCodigo = leitor.IsDBNull(leitor.GetOrdinal("error_code"))
            ? null
            : leitor.GetString(leitor.GetOrdinal("error_code"));
        var erroMensagem = leitor.IsDBNull(leitor.GetOrdinal("error_message"))
            ? null
            : leitor.GetString(leitor.GetOrdinal("error_message"));

        return Resultado<StatusImpressaoNotaDto>.Sucesso(
            MapearStatusImpressao(id, numero, notaStatus, fechadaEm, claimStatus, erroCodigo, erroMensagem));
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado<bool>> ConcluirPorEventoAsync(
        Guid mensagemId,
        Guid operacaoId,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var transacao = await conexao.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            tokenLimite).ConfigureAwait(false);

        if (!await ImpressaoMensageriaQueries.TentarRegistrarInboxAsync(
                conexao,
                transacao,
                mensagemId,
                MessagingTopology.RkBaixaConfirmada,
                correlationId,
                tokenLimite).ConfigureAwait(false))
        {
            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<bool>.Sucesso(false);
        }

        var linhaNota = await NotaQueries.CarregarNotaParaAtualizacaoAsync(
            conexao,
            transacao,
            operacaoId,
            tokenLimite).ConfigureAwait(false);
        if (linhaNota.EhFalha)
        {
            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<bool>.Falha(linhaNota.Erro);
        }

        if (!StatusNFStorage.TentarInterpretar(linhaNota.Valor!.Status, out var statusAtual))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<bool>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        var notaFinal = linhaNota.Valor;
        var fechouAgora = false;
        if (statusAtual == StatusNF.Aberta)
        {
            var linhaFechada = await NotaQueries.FecharNotaAsync(
                conexao,
                transacao,
                operacaoId,
                tokenLimite).ConfigureAwait(false);
            if (linhaFechada is null)
            {
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<bool>.Falha(ErrosDominio.AlteracaoConcorrenteNota);
            }

            notaFinal = linhaFechada;
            fechouAgora = true;
        }

        await IdempotenciaQueries.ConcluirReservasDaNotaAsync(
            conexao,
            transacao,
            notaFinal,
            tokenLimite).ConfigureAwait(false);

        if (fechouAgora)
        {
            await ImpressaoMensageriaQueries.EnfileirarNotaFechadaAsync(
                conexao,
                transacao,
                notaFinal.Id,
                notaFinal.Numero,
                notaFinal.FechadaEm!.Value,
                correlationId,
                traceParent,
                traceState,
                tokenLimite).ConfigureAwait(false);
        }

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<bool>.Sucesso(true);
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado<bool>> RegistrarRejeicaoPorEventoAsync(
        Guid mensagemId,
        Guid operacaoId,
        string codigoErro,
        string motivo,
        string correlationId,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var transacao = await conexao.BeginTransactionAsync(
            IsolationLevel.ReadCommitted,
            tokenLimite).ConfigureAwait(false);

        if (!await ImpressaoMensageriaQueries.TentarRegistrarInboxAsync(
                conexao,
                transacao,
                mensagemId,
                MessagingTopology.RkBaixaRejeitada,
                correlationId,
                tokenLimite).ConfigureAwait(false))
        {
            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<bool>.Sucesso(false);
        }

        const string sql = """
            UPDATE idempotency_keys
            SET status = 'FAILED',
                response_status = 422,
                response_headers = jsonb_build_object(
                    'Content-Type', 'application/problem+json'),
                response_body = jsonb_build_object(
                    'errorCode', $3::text,
                    'message', $4::text),
                locked_until = NULL,
                updated_at = clock_timestamp()
            WHERE scope = $1
              AND resource_id = $2
              AND status = 'PROCESSING';
            """;

        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao, transacao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaAsyncUseCase.EscopoIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, operacaoId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, codigoErro);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, motivo);
        await comando.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<bool>.Sucesso(true);
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    internal static StatusImpressaoNotaDto MapearStatusImpressao(
        Guid id,
        long numero,
        string notaStatus,
        DateTimeOffset? fechadaEm,
        string? claimStatus,
        string? erroCodigo,
        string? erroMensagem)
    {
        if (string.Equals(notaStatus, "FECHADA", StringComparison.Ordinal))
        {
            return new StatusImpressaoNotaDto(id, numero, notaStatus, "CONCLUIDA", fechadaEm, null, null);
        }

        if (string.Equals(claimStatus, ImpressaoSqlHelper.StatusProcessando, StringComparison.Ordinal))
        {
            return new StatusImpressaoNotaDto(id, numero, notaStatus, "PROCESSANDO", fechadaEm, null, null);
        }

        if (string.Equals(claimStatus, ImpressaoSqlHelper.StatusFalha, StringComparison.Ordinal))
        {
            return new StatusImpressaoNotaDto(id, numero, notaStatus, "FALHA", fechadaEm, erroCodigo, erroMensagem);
        }

        return new StatusImpressaoNotaDto(id, numero, notaStatus, "PENDENTE", fechadaEm, null, null);
    }

    private static async Task<Resultado<ImpressaoAssincronaReserva>?> AvaliarIdempotenciaAssincronaAsync(
        NpgsqlTransaction transacao,
        LinhaNotaFiscal linhaNota,
        LinhaIdempotencia idempotencia,
        Guid notaFiscalId,
        string hashRequisicao,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(idempotencia.HashRequisicao, hashRequisicao, StringComparison.Ordinal) ||
            idempotencia.RecursoId != notaFiscalId)
        {
            await transacao.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Falha(ErrosDominio.ConflitoIdempotencia);
        }

        if (string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusConcluido, StringComparison.Ordinal))
        {
            await transacao.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Sucesso(new ImpressaoAssincronaReserva(
                linhaNota.Id,
                linhaNota.Numero,
                linhaNota.Status,
                linhaNota.FechadaEm,
                Reexecutado: true));
        }

        if (string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusProcessando, StringComparison.Ordinal) &&
            idempotencia.LeaseAtivo)
        {
            await transacao.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Sucesso(new ImpressaoAssincronaReserva(
                linhaNota.Id,
                linhaNota.Numero,
                "PROCESSANDO",
                linhaNota.FechadaEm,
                Reexecutado: true));
        }

        if (!string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusFalha, StringComparison.Ordinal) &&
            !string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusProcessando, StringComparison.Ordinal))
        {
            await transacao.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoAssincronaReserva>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        return null;
    }
}
