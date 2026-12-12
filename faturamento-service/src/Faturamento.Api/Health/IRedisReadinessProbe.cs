namespace Faturamento.Api.Health;

public interface IRedisReadinessProbe
{
    Task<bool> VerificarAsync(CancellationToken cancellationToken);
}
