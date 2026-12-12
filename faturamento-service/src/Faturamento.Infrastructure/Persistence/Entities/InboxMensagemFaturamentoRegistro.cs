namespace Faturamento.Infrastructure.Persistence;

public sealed class InboxMensagemFaturamentoRegistro
{
    public Guid MensagemId { get; set; }

    public string Consumidor { get; set; } = string.Empty;

    public string TipoEvento { get; set; } = string.Empty;

    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset RecebidoEm { get; set; }

    public DateTimeOffset ProcessadoEm { get; set; }
}
