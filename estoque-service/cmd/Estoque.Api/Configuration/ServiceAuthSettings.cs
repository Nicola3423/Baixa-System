using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;

namespace Estoque.Api.Configuration;

public sealed record ServiceAuthSettings(string BillingToken)
{
    public const string HeaderName = "X-Service-Token";
    public const string BillingPolicy = "BillingService";

    public static ServiceAuthSettings FromConfiguration(
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var token = configuration["ServiceAuth:BillingToken"];
        if (string.IsNullOrWhiteSpace(token) || Encoding.UTF8.GetByteCount(token) < 32)
        {
            throw new InvalidOperationException(
                "ServiceAuth:BillingToken is required and must contain at least 32 UTF-8 bytes.");
        }

        if (environment.IsProduction() && IsPlaceholder(token))
        {
            throw new InvalidOperationException(
                "ServiceAuth:BillingToken must not use a development placeholder in Production.");
        }

        return new ServiceAuthSettings(token);
    }

    private static bool IsPlaceholder(string token) =>
        token.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("development", StringComparison.OrdinalIgnoreCase) ||
        token.Contains("dev-only", StringComparison.OrdinalIgnoreCase);

    public bool Matches(AuthorizationHandlerContext context)
    {
        if (context.Resource is not HttpContext httpContext ||
            !httpContext.Request.Headers.TryGetValue(HeaderName, out var values) ||
            values.Count != 1)
        {
            return false;
        }

        var provided = Encoding.UTF8.GetBytes(values[0]?.ToString() ?? string.Empty);
        var expected = Encoding.UTF8.GetBytes(BillingToken);
        return provided.Length == expected.Length &&
               CryptographicOperations.FixedTimeEquals(provided, expected);
    }
}
