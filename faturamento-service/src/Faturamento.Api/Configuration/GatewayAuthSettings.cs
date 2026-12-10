using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace Faturamento.Api.Configuration;

public sealed record GatewayAuthSettings(string Token)
{
    public const string ChaveConfiguracao = "GATEWAY_SERVICE_TOKEN";
    public const string NomeCabecalho = "X-Gateway-Token";
    public const string NomePolitica = "GatewayAuth";

    public static GatewayAuthSettings DaConfiguracao(
        IConfiguration configuracao,
        IHostEnvironment ambiente) =>
        Criar(configuracao[ChaveConfiguracao], ambiente.IsProduction());

    public static GatewayAuthSettings Criar(string? token, bool ehProducao)
    {
        if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                $"{ChaveConfiguracao} é obrigatório e deve conter ao menos 32 bytes UTF-8.");
        }

        if (ehProducao && EhPlaceholder(token))
        {
            throw new InvalidOperationException(
                $"{ChaveConfiguracao} não pode usar placeholder de desenvolvimento em Production.");
        }

        return new GatewayAuthSettings(token);
    }

    public bool Corresponde(AuthorizationHandlerContext contexto)
    {
        if (contexto.Resource is not HttpContext httpContext ||
            !httpContext.Request.Headers.TryGetValue(NomeCabecalho, out var valores) ||
            valores.Count != 1)
        {
            return false;
        }

        var fornecido = Encoding.UTF8.GetBytes(valores[0]?.ToString() ?? string.Empty);
        var esperado = Encoding.UTF8.GetBytes(Token);
        return fornecido.Length == esperado.Length &&
               CryptographicOperations.FixedTimeEquals(fornecido, esperado);
    }

    private static bool EhPlaceholder(string token) =>
        token.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("development", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("dev-only", StringComparison.OrdinalIgnoreCase);
}
