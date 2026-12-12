namespace Faturamento.Infrastructure.Persistence;

public sealed class ProdutoCatalogoRegistro
{
    public Guid Id { get; set; }
    public string Codigo { get; set; } = string.Empty;
    public string Descricao { get; set; } = string.Empty;
    public bool Ativo { get; set; }
    public long Versao { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
}
