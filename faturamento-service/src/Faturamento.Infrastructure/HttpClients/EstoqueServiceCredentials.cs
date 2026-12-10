using System.Text;

namespace Faturamento.Infrastructure.HttpClients;

public sealed record EstoqueServiceCredentials(string Token)
{
    public const string NomeCabecalho = "X-Service-Token";

    public static EstoqueServiceCredentials Criar(string? token, bool ehProducao = false)
    {
        if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                "Services:EstoqueServiceToken é obrigatório e deve conter ao menos 32 bytes UTF-8.");
        }

        if (ehProducao &&
            (token.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
             token.Contains("development", StringComparison.OrdinalIgnoreCase) ||
             token.Contains("dev-only", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "Services:EstoqueServiceToken não pode usar placeholder de desenvolvimento em Production.");
        }

        return new EstoqueServiceCredentials(token);
    }
}
