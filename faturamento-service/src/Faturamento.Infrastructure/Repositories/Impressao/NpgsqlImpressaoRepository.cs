using System.Data;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Messaging;
using Faturamento.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

/// <summary>
/// Repositório ADO.NET (Npgsql) para o fluxo síncrono de impressão com reserva e fechamento em duas fases.
/// </summary>
public sealed class NpgsqlImpressaoRepository : IImpressaoRepository
{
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
            return Resultado<ImpressaoReserva>.Falha(linhaNota.Erro);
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
            var decisaoExistente = await AvaliarIdempotenciaExistenteAsync(
                conexao,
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
            return Resultado<ImpressaoReserva>.Falha(nota.Erro);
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
            return Resultado<ImpressaoReserva>.Falha(reserva.Erro);
        }

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<ImpressaoReserva>.Sucesso(new ImpressaoReserva(nota.Valor!, Reexecutado: false));
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado<NotaFiscal>> ConcluirAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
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
            return Resultado<NotaFiscal>.Falha(linhaNota.Erro);
        }

        var idempotencia = await IdempotenciaQueries.CarregarIdempotenciaParaAtualizacaoAsync(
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

        if (string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusConcluido, StringComparison.Ordinal))
        {
            var reexecutada = await NotaQueries.CarregarNotaComItensAsync(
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

        if (!string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusProcessando, StringComparison.Ordinal))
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

        var itens = await NotaQueries.CarregarItensAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (itens.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(itens.Erro);
        }

        var linhaFechada = await NotaQueries.FecharNotaAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (linhaFechada is null)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.AlteracaoConcorrenteNota);
        }

        var notaFechada = NotaQueries.RestaurarNota(linhaFechada, itens.Valor!);
        if (notaFechada.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return notaFechada;
        }

        if (!await IdempotenciaQueries.ConcluirReservaAsync(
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

        var (traceParent, traceState, correlationId) = MessagingTelemetry.CapturarContextoAtual();
        await ImpressaoMensageriaQueries.EnfileirarNotaFechadaAsync(
            conexao,
            transacao,
            notaFechada.Valor!.Id,
            notaFechada.Valor.Numero,
            notaFechada.Valor.FechadaEm!.Value,
            correlationId,
            traceParent,
            traceState,
            tokenLimite).ConfigureAwait(false);

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return notaFechada;
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado> RegistrarFalhaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        Erro motivo,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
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

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Smallint, ImpressaoSqlHelper.ObterStatusResposta(motivo.Tipo));
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, motivo.Codigo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, motivo.Mensagem);

        var afetadas = await comando.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);
        return afetadas == 1
            ? Resultado.Sucesso()
            : Resultado.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado> LiberarReservaParaRetentativaAsync(
        Guid notaFiscalId,
        string escopo,
        string chaveIdempotencia,
        string hashRequisicao,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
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

        await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
        await using var comando = ImpressaoSqlHelper.CriarComando(sql, conexao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, escopo);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, chaveIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, hashRequisicao);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, notaFiscalId);

        var afetadas = await comando.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);
        return afetadas == 1
            ? Resultado.Sucesso()
            : Resultado.Falha(ErrosDominio.ReservaIdempotenciaPerdida);
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    private static async Task<Resultado<ImpressaoReserva>?> AvaliarIdempotenciaExistenteAsync(
        NpgsqlConnection conexao,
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
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ConflitoIdempotencia);
        }

        if (string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusConcluido, StringComparison.Ordinal))
        {
            var notaReexecutada = await NotaQueries.CarregarNotaComItensAsync(
                conexao,
                transacao,
                linhaNota,
                cancellationToken).ConfigureAwait(false);
            if (notaReexecutada.EhFalha || notaReexecutada.Valor!.Status != StatusNF.Fechada)
            {
                await transacao.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
            }

            await transacao.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Sucesso(
                new ImpressaoReserva(notaReexecutada.Valor, Reexecutado: true));
        }

        if (string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusProcessando, StringComparison.Ordinal) &&
            idempotencia.LeaseAtivo)
        {
            await transacao.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.IdempotenciaEmAndamento);
        }

        if (!string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusFalha, StringComparison.Ordinal) &&
            !string.Equals(idempotencia.Status, ImpressaoSqlHelper.StatusProcessando, StringComparison.Ordinal))
        {
            await transacao.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return Resultado<ImpressaoReserva>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        return null;
    }
}
