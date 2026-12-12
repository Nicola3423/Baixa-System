namespace Estoque.Api.Health;

public interface IDatabaseReadinessProbe
{
    Task<bool> VerificarAsync(CancellationToken cancellationToken);
}
