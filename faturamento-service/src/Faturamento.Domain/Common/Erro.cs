namespace Faturamento.Domain.Common;

public sealed record Erro(string Codigo, string Mensagem, TipoErro Tipo)
{
    public static readonly Erro Nenhum = new(string.Empty, string.Empty, TipoErro.Nenhum);
}
