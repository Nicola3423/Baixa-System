namespace Faturamento.Infrastructure.Messaging;

public interface IRabbitMqPublisher
{
    Task PublicarEventoAsync(
        PublicacaoAmqp publicacao,
        CancellationToken cancellationToken);

    Task PublicarEmExchangeAsync(
        string exchange,
        string routingKey,
        PublicacaoAmqp publicacao,
        CancellationToken cancellationToken);
}
