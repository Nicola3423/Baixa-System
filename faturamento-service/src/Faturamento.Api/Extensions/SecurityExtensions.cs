using System.Text;
using Faturamento.Api.Configuration;
using Faturamento.Api.Errors;
using Faturamento.Api.Middleware;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace Faturamento.Api.Extensions;

internal static class SecurityExtensions
{
    public static IServiceCollection AdicionarSegurancaECors(
        this IServiceCollection servicos,
        IConfiguration configuracao,
        IHostEnvironment ambiente)
    {
        var jwt = JwtSettings.DaConfiguracao(configuracao, ambiente);
        var autenticacaoGateway = GatewayAuthSettings.DaConfiguracao(configuracao, ambiente);

        servicos
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(opcoes =>
            {
                opcoes.MapInboundClaims = false;
                opcoes.SaveToken = false;
                opcoes.RequireHttpsMetadata = !ambiente.IsDevelopment();
                opcoes.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Segredo)),
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Emissor,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audiencia,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    RequireSignedTokens = true,
                    ClockSkew = jwt.ToleranciaRelogio,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                };
                opcoes.Events = new JwtBearerEvents
                {
                    OnChallenge = async contexto =>
                    {
                        if (contexto.Response.HasStarted)
                        {
                            return;
                        }

                        contexto.HandleResponse();
                        contexto.Response.Headers.WWWAuthenticate = "Bearer";
                        await ApiProblemDetails.EscreverAsync(
                            contexto.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            "Não autenticado",
                            "Um Bearer token válido é necessário para acessar este recurso.",
                            "auth.unauthorized").ConfigureAwait(false);
                    },
                    OnForbidden = contexto => ApiProblemDetails.EscreverAsync(
                        contexto.HttpContext,
                        StatusCodes.Status403Forbidden,
                        "Acesso negado",
                        "O token não possui permissão para acessar este recurso.",
                        "auth.forbidden"),
                };
            });

        servicos.AddAuthorization(opcoes =>
        {
            opcoes.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
            opcoes.AddPolicy(GatewayAuthSettings.NomePolitica, politica =>
                politica.RequireAssertion(autenticacaoGateway.Corresponde));
        });

        var origensPermitidas = configuracao.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        servicos.AddCors(opcoes =>
        {
            opcoes.AddDefaultPolicy(politica =>
            {
                if (origensPermitidas.Length > 0)
                {
                    politica.WithOrigins(origensPermitidas)
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .WithExposedHeaders(
                            CorrelationIdMiddleware.NomeCabecalho,
                            "Idempotency-Replayed");
                }
            });
        });

        return servicos;
    }
}
