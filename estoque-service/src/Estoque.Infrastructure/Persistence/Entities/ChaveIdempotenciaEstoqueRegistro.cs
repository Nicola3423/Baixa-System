namespace Estoque.Infrastructure.Persistence;

public sealed class ChaveIdempotenciaEstoqueRegistro
{
    public string Escopo { get; set; } = string.Empty;

    public string ChaveIdempotencia { get; set; } = string.Empty;

    public string HashRequisicao { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public short? StatusResposta { get; set; }

    public string? CabecalhosResposta { get; set; }

    public string? CorpoResposta { get; set; }

    public Guid? RecursoId { get; set; }

    public DateTimeOffset? BloqueadoAte { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset ExpiraEm { get; set; }
}
