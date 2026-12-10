namespace Faturamento.Domain.Enums;

public enum StatusNF
{
    Aberta = 1,
    Fechada = 2,
}

public static class StatusNFStorage
{
    public static bool TentarInterpretar(string? valor, out StatusNF status)
    {
        switch (valor)
        {
            case "ABERTA":
                status = StatusNF.Aberta;
                return true;
            case "FECHADA":
                status = StatusNF.Fechada;
                return true;
            default:
                status = default;
                return false;
        }
    }

    public static string ParaValorBanco(this StatusNF status) => status switch
    {
        StatusNF.Aberta => "ABERTA",
        StatusNF.Fechada => "FECHADA",
        _ => string.Empty,
    };
}
