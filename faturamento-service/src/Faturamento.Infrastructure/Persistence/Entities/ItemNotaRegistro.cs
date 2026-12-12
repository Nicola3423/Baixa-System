namespace Faturamento.Infrastructure.Persistence;

public sealed class ItemNotaRegistro
{
    public Guid Id { get; set; }

    public Guid NotaFiscalId { get; set; }

    public Guid ProdutoId { get; set; }

    public string ProdutoCodigo { get; set; } = string.Empty;

    public string ProdutoDescricao { get; set; } = string.Empty;

    public int Quantidade { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public NotaFiscalRegistro? NotaFiscal { get; set; }
}
