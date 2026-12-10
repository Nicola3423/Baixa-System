using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace Estoque.Api.Configuration;

public sealed record ServiceAuthSettings(string TokenFaturamento)
{
    public const string NomeCabecalho = "X-Service-Token";
    public const string PoliticaFaturamento = "BillingService";

    public static ServiceAuthSettings DaConfiguracao(
        IConfiguration configuracao,
        IHostEnvironment ambiente)
    {
        var token = configuracao["ServiceAuth:BillingToken"];
        if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                "ServiceAuth:BillingToken é obrigatório e deve conter ao menos 32 bytes UTF-8.");
        }

        if (ambiente.IsProduction() && EhPlaceholder(token))
        {
            throw new InvalidOperationException(
                "ServiceAuth:BillingToken não pode usar placeholder de desenvolvimento em Production.");
        }

        return new ServiceAuthSettings(token);
    }

    private static bool EhPlaceholder(string token) =>
        token.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("development", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("dev-only", StringComparison.OrdinalIgnoreCase);

    public bool Corresponde(AuthorizationHandlerContext contexto)
    {
        if (contexto.Resource is not HttpContext httpContext ||
            !httpContext.Request.Headers.TryGetValue(NomeCabecalho, out var valores) ||
            valores.Count != 1)
        {
            return false;
        }

        var fornecido = Encoding.UTF8.GetBytes(valores[0]?.ToString() ?? string.Empty);
        var esperado = Encoding.UTF8.GetBytes(TokenFaturamento);
        return fornecido.Length == esperado.Length &&
               CryptographicOperations.FixedTimeEquals(fornecido, esperado);
    }
}
