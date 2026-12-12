namespace Faturamento.Infrastructure.Messaging;

public interface IProdutoCatalogoEventoHandler
{
    Task<ResultadoProcessamentoEvento> ProcessarAsync(
        Guid mensagemId,
        string tipoEvento,
        ProdutoDominioEvento evento,
        string correlationId,
        CancellationToken cancellationToken);
}
