namespace Faturamento.Infrastructure.Persistence;

public sealed class NotaFiscalRegistro
{
    public Guid Id { get; set; }

    public long Numero { get; set; }

    public string Status { get; set; } = "ABERTA";

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset? FechadaEm { get; set; }

    public List<ItemNotaRegistro> Itens { get; } = [];
}
