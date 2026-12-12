using System.Text.Json;
using Estoque.Application.Services;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Infrastructure.Persistence;
using Estoque.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Estoque.Infrastructure.Messaging;

public sealed class EfEstoqueBaixaEventoHandler : IEstoqueBaixaEventoHandler
{
    public const string NomeConsumidor = "estoque.baixa-solicitada";
    private const string NomeSavepointBaixa = "baixa_lote";
    private static readonly JsonSerializerOptions OpcoesJson = new(JsonSerializerDefaults.Web);

    private readonly EstoqueDbContext _dbContext;
    private readonly EfEstoqueBaixaRepository _repositorioBaixa;
    private readonly TimeProvider _relogio;

    public EfEstoqueBaixaEventoHandler(
        EstoqueDbContext dbContext,
        TimeProvider relogio,
        EfEstoqueBaixaRepository? repositorioBaixa = null)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(relogio);
        _dbContext = dbContext;
        _repositorioBaixa = repositorioBaixa ?? new EfEstoqueBaixaRepository(dbContext);
        _relogio = relogio;
    }

    public async Task<ResultadoProcessamentoBaixa> ProcessarAsync(
        Guid mensagemId,
        BaixaEstoqueSolicitadaEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(PostgresErrorTranslator.TempoLimiteConsultaSegundos));

        try
        {
            await using var transacao = await _dbContext.Database
                .BeginTransactionAsync(tempoLimite.Token)
                .ConfigureAwait(false);

            if (!await TentarRegistrarInboxAsync(mensagemId, correlationId, tempoLimite.Token)
                    .ConfigureAwait(false))
            {
                await transacao.CommitAsync(tempoLimite.Token).ConfigureAwait(false);
                return new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Duplicada);
            }

            var itensNormalizados = NormalizarItens(evento);
            if (itensNormalizados.EhFalha)
            {
                return await ConfirmarRejeicaoAsync(
                    transacao,
                    evento.OperacaoId,
                    itensNormalizados.Erro,
                    correlationId,
                    traceParent,
                    traceState,
                    tempoLimite.Token).ConfigureAwait(false);
            }

            await transacao.CreateSavepointAsync(NomeSavepointBaixa, tempoLimite.Token)
                .ConfigureAwait(false);

            var hashRequisicao = BaixaEstoqueItemNormalizer.CalcularHashRequisicao(
                evento.OperacaoId,
                itensNormalizados.Valor!);
            var resultadoBaixa = await _repositorioBaixa.ExecutarNaTransacaoAtivaAsync(
                evento.OperacaoId,
                evento.ChaveIdempotenciaDownstream.Trim(),
                hashRequisicao,
                itensNormalizados.Valor!,
                _relogio.GetUtcNow(),
                tempoLimite.Token).ConfigureAwait(false);

            if (resultadoBaixa.EhSucesso)
            {
                await transacao.ReleaseSavepointAsync(NomeSavepointBaixa, tempoLimite.Token)
                    .ConfigureAwait(false);
                AdicionarEventoOutbox(
                    MessagingTopology.RkBaixaConfirmada,
                    resultadoBaixa.Valor!.OperacaoId,
                    new BaixaEstoqueConfirmadaEvento(
                        resultadoBaixa.Valor.OperacaoId,
                        resultadoBaixa.Valor.Reexecutado,
                        resultadoBaixa.Valor.Itens
                            .Select(item => new BaixaEstoqueItemConfirmado(item.ProdutoId, item.Saldo, item.Versao))
                            .ToArray(),
                        correlationId,
                        _relogio.GetUtcNow()),
                    correlationId,
                    traceParent,
                    traceState);
                await _dbContext.SaveChangesAsync(tempoLimite.Token).ConfigureAwait(false);
                await transacao.CommitAsync(tempoLimite.Token).ConfigureAwait(false);
                return new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Processada);
            }

            if (EhFalhaTransitoria(resultadoBaixa.Erro))
            {
                await transacao.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new ResultadoProcessamentoBaixa(
                    StatusProcessamentoBaixa.FalhaTransitoria,
                    resultadoBaixa.Erro.Codigo);
            }

            await transacao.RollbackToSavepointAsync(NomeSavepointBaixa, tempoLimite.Token)
                .ConfigureAwait(false);
            _dbContext.ChangeTracker.Clear();

            return await ConfirmarRejeicaoAsync(
                transacao,
                evento.OperacaoId,
                resultadoBaixa.Erro,
                correlationId,
                traceParent,
                traceState,
                tempoLimite.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception excecao) when (EhExcecaoTransitoria(excecao))
        {
            return new ResultadoProcessamentoBaixa(
                StatusProcessamentoBaixa.FalhaTransitoria,
                excecao.GetType().Name);
        }
    }

    public static Resultado<IReadOnlyList<BaixaEstoqueItem>> NormalizarItens(
        BaixaEstoqueSolicitadaEvento evento) =>
        BaixaEstoqueItemNormalizer.Normalizar(
            evento.OperacaoId,
            evento.ChaveIdempotenciaDownstream,
            evento.Itens?.Select(item => (item.ProdutoId, item.Quantidade)).ToArray());

    public static bool EhFalhaTransitoria(Erro erro) =>
        erro.Tipo is TipoErro.DependenciaIndisponivel or TipoErro.TempoLimiteDependencia or TipoErro.Cancelado ||
        string.Equals(erro.Codigo, ErrosDominio.IdempotenciaEmAndamento.Codigo, StringComparison.Ordinal);

    public static bool EhExcecaoTransitoria(Exception excecao) =>
        PostgresErrorTranslator.EhExcecaoTransitoria(excecao);

    private async Task<bool> TentarRegistrarInboxAsync(
        Guid mensagemId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var inserido = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inbox_messages (message_id, consumer, event_type, correlation_id)
            VALUES ({mensagemId}, {NomeConsumidor}, {MessagingTopology.RkBaixaSolicitada}, {correlationId})
            ON CONFLICT (message_id) DO NOTHING;
            """, cancellationToken).ConfigureAwait(false);
        return inserido == 1;
    }

    private async Task<ResultadoProcessamentoBaixa> ConfirmarRejeicaoAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transacao,
        Guid operacaoId,
        Erro erro,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        AdicionarEventoOutbox(
            MessagingTopology.RkBaixaRejeitada,
            operacaoId,
            new BaixaEstoqueRejeitadaEvento(
                operacaoId,
                erro.Codigo,
                erro.Mensagem,
                correlationId,
                _relogio.GetUtcNow()),
            correlationId,
            traceParent,
            traceState);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transacao.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Processada);
    }

    private void AdicionarEventoOutbox<TEvento>(
        string routingKey,
        Guid agregadoId,
        TEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState)
    {
        var agora = _relogio.GetUtcNow();
        _dbContext.OutboxMensagens.Add(new OutboxMensagemEstoqueRegistro
        {
            Id = Guid.NewGuid(),
            TipoEvento = routingKey,
            ChaveRoteamento = routingKey,
            AgregadoId = agregadoId,
            Payload = JsonSerializer.Serialize(evento, OpcoesJson),
            CorrelationId = correlationId,
            TraceParent = traceParent,
            TraceState = traceState,
            Status = "PENDING",
            Tentativas = 0,
            ProximaTentativaEm = agora,
            CriadoEm = agora,
        });
    }
}
