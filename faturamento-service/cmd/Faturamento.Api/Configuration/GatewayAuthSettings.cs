using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace Faturamento.Api.Configuration;

public sealed record GatewayAuthSettings(string Token)
{
    public const string ConfigurationKey = "GATEWAY_SERVICE_TOKEN";
    public const string HeaderName = "X-Gateway-Token";
    public const string PolicyName = "GatewayAuth";

    public static GatewayAuthSettings FromConfiguration(
        IConfiguration configuration,
        IHostEnvironment environment) =>
        Create(configuration[ConfigurationKey], environment.IsProduction());

    public static GatewayAuthSettings Create(string? token, bool isProduction)
    {
        if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                $"{ConfigurationKey} is required and must contain at least 32 UTF-8 bytes.");
        }

        if (isProduction && IsPlaceholder(token))
        {
            throw new InvalidOperationException(
                $"{ConfigurationKey} must not use a development placeholder in Production.");
        }

        return new GatewayAuthSettings(token);
    }

    public bool Matches(AuthorizationHandlerContext context)
    {
        if (context.Resource is not HttpContext httpContext ||
            !httpContext.Request.Headers.TryGetValue(HeaderName, out var values) ||
            values.Count != 1)
        {
            return false;
        }

        var provided = Encoding.UTF8.GetBytes(values[0]?.ToString() ?? string.Empty);
        var expected = Encoding.UTF8.GetBytes(Token);
        return provided.Length == expected.Length &&
               CryptographicOperations.FixedTimeEquals(provided, expected);
    }

    private static bool IsPlaceholder(string token) =>
        token.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("development", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("dev-only", StringComparison.OrdinalIgnoreCase);
}
