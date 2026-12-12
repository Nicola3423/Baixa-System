namespace Faturamento.Infrastructure.Messaging;

public interface IResultadoBaixaEventoHandler
{
    Task<ResultadoProcessamentoEvento> ProcessarConfirmacaoAsync(
        Guid mensagemId,
        BaixaEstoqueConfirmadaEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken);

    Task<ResultadoProcessamentoEvento> ProcessarRejeicaoAsync(
        Guid mensagemId,
        BaixaEstoqueRejeitadaEvento evento,
        string correlationId,
        CancellationToken cancellationToken);
}
