namespace Faturamento.Infrastructure.Persistence;

public sealed class OutboxMensagemFaturamentoRegistro
{
    public Guid Id { get; set; }

    public string TipoEvento { get; set; } = string.Empty;

    public string ChaveRoteamento { get; set; } = string.Empty;

    public Guid AgregadoId { get; set; }

    public string Payload { get; set; } = "{}";

    public string CorrelationId { get; set; } = string.Empty;

    public string? TraceParent { get; set; }

    public string? TraceState { get; set; }

    public string Status { get; set; } = "PENDING";

    public int Tentativas { get; set; }

    public DateTimeOffset ProximaTentativaEm { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset? PublicadoEm { get; set; }

    public string? UltimoErro { get; set; }
}
