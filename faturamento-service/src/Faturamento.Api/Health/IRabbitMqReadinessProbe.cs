namespace Faturamento.Api.Health;

public interface IRabbitMqReadinessProbe
{
    Task<bool> VerificarAsync(CancellationToken cancellationToken);
}
