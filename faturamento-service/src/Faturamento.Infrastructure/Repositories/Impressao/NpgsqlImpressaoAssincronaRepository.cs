using System.Data;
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
/// Repositório ADO.NET (Npgsql) para o fluxo assíncrono de impressão via Outbox/Inbox e eventos RabbitMQ.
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
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaUseCase.EscopoIdempotencia);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Uuid, operacaoId);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, codigoErro);
        ImpressaoSqlHelper.AdicionarParametro(comando, NpgsqlDbType.Text, motivo);
        await comando.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado<bool>.Sucesso(true);
    }, cancellationToken, capturarExcecaoDesconhecida: true);

    public Task<Resultado> EnfileirarReconciliacaoAsync(
        Guid notaFiscalId,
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
            return Resultado.Falha(linhaNota.Erro);
        }

        if (!string.Equals(linhaNota.Valor!.Status, "ABERTA", StringComparison.Ordinal))
        {
            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Sucesso();
        }

        var itens = await NotaQueries.CarregarItensAsync(
            conexao,
            transacao,
            notaFiscalId,
            tokenLimite).ConfigureAwait(false);
        if (itens.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Falha(itens.Erro);
        }

        var agregados = ImpressaoMensageriaQueries.AgregarItensEvento(itens.Valor!);
        if (agregados.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Falha(agregados.Erro);
        }

        await ImpressaoMensageriaQueries.EnfileirarBaixaSolicitadaAsync(
            conexao,
            transacao,
            notaFiscalId,
            chaveIdempotenciaDownstream,
            agregados.Valor!,
            correlationId,
            traceParent,
            traceState,
            tokenLimite).ConfigureAwait(false);

        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado.Sucesso();
    }, cancellationToken, capturarExcecaoDesconhecida: true);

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
