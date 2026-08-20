using System.Text;

namespace Faturamento.Infrastructure.HttpClients;

public sealed record EstoqueServiceCredentials(string Token)
{
    public const string HeaderName = "X-Service-Token";

    public static EstoqueServiceCredentials Create(string? token, bool isProduction = false)
    {
        if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                "Services:EstoqueServiceToken is required and must contain at least 32 UTF-8 bytes.");
        }

        if (isProduction &&
            (token.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
             token.Contains("development", StringComparison.OrdinalIgnoreCase) ||
             token.Contains("dev-only", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "Services:EstoqueServiceToken must not use a development placeholder in Production.");
        }

        return new EstoqueServiceCredentials(token);
    }
}
