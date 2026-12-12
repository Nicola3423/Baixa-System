namespace Estoque.Infrastructure.Messaging;

public interface IEstoqueBaixaEventoHandler
{
    Task<ResultadoProcessamentoBaixa> ProcessarAsync(
        Guid mensagemId,
        BaixaEstoqueSolicitadaEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken);
}
