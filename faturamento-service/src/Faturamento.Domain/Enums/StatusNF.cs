namespace Faturamento.Domain.Enums;

public enum StatusNF
{
    Aberta = 1,
    Fechada = 2,
}

public static class StatusNFStorage
{
    public static bool TryParse(string? value, out StatusNF status)
    {
        switch (value)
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

    public static string ToDatabaseValue(this StatusNF status) => status switch
    {
        StatusNF.Aberta => "ABERTA",
        StatusNF.Fechada => "FECHADA",
        _ => string.Empty,
    };
}
