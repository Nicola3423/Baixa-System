using Estoque.Infrastructure.Persistence;

namespace Estoque.Api.Health;

public sealed class DatabaseReadinessProbe : IDatabaseReadinessProbe
{
    private readonly DatabaseManager _bancoDados;

    public DatabaseReadinessProbe(DatabaseManager bancoDados)
    {
        _bancoDados = bancoDados;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        _bancoDados.EstaSaudavelAsync(cancellationToken);
}
