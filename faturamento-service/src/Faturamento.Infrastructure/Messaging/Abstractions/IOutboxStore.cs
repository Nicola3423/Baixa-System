namespace Faturamento.Infrastructure.Messaging;

public interface IOutboxStore
{
    Task<IReadOnlyList<OutboxMensagemPendente>> ReservarLotePendenteAsync(
        int limite,
        CancellationToken cancellationToken);

    Task MarcarPublicadoAsync(Guid mensagemId, CancellationToken cancellationToken);

    Task RegistrarFalhaPublicacaoAsync(
        Guid mensagemId,
        int novaContagemTentativas,
        TimeSpan atraso,
        string erro,
        bool marcarFalhaDefinitiva,
        CancellationToken cancellationToken);

    Task<long> ContarPendentesAsync(CancellationToken cancellationToken);
}
