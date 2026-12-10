using System.Text;

namespace Faturamento.Api.Configuration;

public sealed record JwtSettings(
    string Emissor,
    string Audiencia,
    string Segredo,
    TimeSpan ToleranciaRelogio)
{
    public static JwtSettings DaConfiguracao(
        IConfiguration configuracao,
        IHostEnvironment ambiente)
    {
        var emissor = configuracao["Jwt:Issuer"];
        var audiencia = configuracao["Jwt:Audience"];
        var segredo = configuracao["Jwt:Secret"];
        var toleranciaSegundos = configuracao.GetValue("Jwt:ClockSkewSeconds", 30);

        if (string.IsNullOrWhiteSpace(emissor))
        {
            throw new InvalidOperationException("Jwt:Issuer é obrigatório.");
        }

        if (string.IsNullOrWhiteSpace(audiencia))
        {
            throw new InvalidOperationException("Jwt:Audience é obrigatório.");
        }

        if (string.IsNullOrWhiteSpace(segredo) || Encoding.UTF8.GetByteCount(segredo) < 32)
        {
            throw new InvalidOperationException("Jwt:Secret deve conter ao menos 32 bytes UTF-8.");
        }

        if (toleranciaSegundos is < 0 or > 300)
        {
            throw new InvalidOperationException("Jwt:ClockSkewSeconds deve estar entre 0 e 300.");
        }

        if (ambiente.IsProduction() &&
            (segredo.Contains("change-me", StringComparison.OrdinalIgnoreCase) ||
             segredo.Contains("development", StringComparison.OrdinalIgnoreCase) ||
             segredo.Contains("dev-only", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Jwt:Secret contém um placeholder proibido em produção.");
        }

        return new JwtSettings(
            emissor.Trim(),
            audiencia.Trim(),
            segredo,
            TimeSpan.FromSeconds(toleranciaSegundos));
    }
}
