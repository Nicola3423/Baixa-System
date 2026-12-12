using Faturamento.Infrastructure.Messaging;

namespace Faturamento.Api.Health;

public sealed class RabbitMqReadinessProbe : IRabbitMqReadinessProbe
{
    private readonly RabbitMqConnectionManager _rabbitMq;

    public RabbitMqReadinessProbe(RabbitMqConnectionManager rabbitMq)
    {
        _rabbitMq = rabbitMq;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        _rabbitMq.EstaSaudavelAsync(cancellationToken);
}
