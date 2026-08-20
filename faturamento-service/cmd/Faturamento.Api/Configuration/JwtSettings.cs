using System.Text;

namespace Faturamento.Api.Configuration;

public sealed record JwtSettings(
    string Issuer,
    string Audience,
    string Secret,
    TimeSpan ClockSkew)
{
    public static JwtSettings FromConfiguration(
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var issuer = configuration["Jwt:Issuer"];
        var audience = configuration["Jwt:Audience"];
        var secret = configuration["Jwt:Secret"];
        var clockSkewSeconds = configuration.GetValue("Jwt:ClockSkewSeconds", 30);

        if (string.IsNullOrWhiteSpace(issuer))
        {
            throw new InvalidOperationException("Jwt:Issuer is required.");
        }

        if (string.IsNullOrWhiteSpace(audience))
        {
            throw new InvalidOperationException("Jwt:Audience is required.");
        }

        if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
        {
            throw new InvalidOperationException("Jwt:Secret must contain at least 32 UTF-8 bytes.");
        }

        if (clockSkewSeconds is < 0 or > 300)
        {
            throw new InvalidOperationException("Jwt:ClockSkewSeconds must be between 0 and 300.");
        }

        if (environment.IsProduction() &&
            (secret.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
             secret.Contains("dev-only", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Jwt:Secret contains a forbidden production placeholder.");
        }

        return new JwtSettings(
            issuer.Trim(),
            audience.Trim(),
            secret,
            TimeSpan.FromSeconds(clockSkewSeconds));
    }
}
