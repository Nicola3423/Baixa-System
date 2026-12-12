namespace Faturamento.Infrastructure.Persistence;

public sealed class ChaveIdempotenciaRegistro
{
    public string Escopo { get; set; } = string.Empty;

    public string ChaveIdempotencia { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public Guid? RecursoId { get; set; }

    public DateTimeOffset? BloqueadoAte { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset ExpiraEm { get; set; }
}
