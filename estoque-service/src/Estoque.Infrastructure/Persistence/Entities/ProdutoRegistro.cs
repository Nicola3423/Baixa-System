namespace Estoque.Infrastructure.Persistence;

public sealed class ProdutoRegistro
{
    public Guid Id { get; set; }

    public string Codigo { get; set; } = string.Empty;

    public string Descricao { get; set; } = string.Empty;

    public int Saldo { get; set; }

    public long Versao { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset? ExcluidoEm { get; set; }
}
