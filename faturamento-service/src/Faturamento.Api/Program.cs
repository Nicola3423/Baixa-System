using System.Text;
using Faturamento.Api.Configuration;
using Faturamento.Api.Errors;
using Faturamento.Api.Health;
using Faturamento.Api.Middleware;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Infrastructure.HttpClients;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

if (args is ["--healthcheck"])
{
    return await ExecutarHealthCheckContainerAsync().ConfigureAwait(false);
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    options.UseUtcTimestamp = true;
});

var stringConexaoPostgres = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres é obrigatório.");
var stringConexaoRedis = builder.Configuration["Redis:ConnectionString"]
    ?? throw new InvalidOperationException("Redis:ConnectionString é obrigatório.");
var valorUrlEstoque = builder.Configuration["Services:EstoqueUrl"];
if (!Uri.TryCreate(valorUrlEstoque, UriKind.Absolute, out var urlEstoque) ||
    (!string.Equals(urlEstoque.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
     !string.Equals(urlEstoque.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
{
    throw new InvalidOperationException(
        "Services:EstoqueUrl deve ser uma URL absoluta HTTP ou HTTPS.");
}

var jwt = JwtSettings.DaConfiguracao(builder.Configuration, builder.Environment);
var autenticacaoGateway = GatewayAuthSettings.DaConfiguracao(
    builder.Configuration,
    builder.Environment);
var credenciaisEstoque = EstoqueServiceCredentials.Criar(
    builder.Configuration["Services:EstoqueServiceToken"],
    builder.Environment.IsProduction());
var endpointOtlp = ResolverEndpointOtlpOpcional(builder.Configuration);

builder.Services.AddSingleton(_ => DatabaseManager.Criar(stringConexaoPostgres));
builder.Services.AddDbContext<FaturamentoDbContext>((provedorServicos, opcoes) =>
{
    var bancoDados = provedorServicos.GetRequiredService<DatabaseManager>();
    opcoes.UseNpgsql(bancoDados.FonteDados, npgsql =>
        npgsql.CommandTimeout(5));
});
builder.Services.AddSingleton<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
builder.Services.AddSingleton<IRedisReadinessProbe>(_ =>
    new RedisReadinessProbe(stringConexaoRedis));
builder.Services.AddScoped<IImpressaoRepository, NpgsqlImpressaoRepository>();
builder.Services.AddScoped<INotaRepository, EfNotaRepository>();
builder.Services.AddScoped<IImprimirNotaUseCase, ImprimirNotaUseCase>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<NotaUseCases>();
builder.Services.AddSingleton<EstoqueResiliencePolicy>();
builder.Services.AddSingleton(credenciaisEstoque);
builder.Services
    .AddHttpClient<IEstoqueClient, EstoqueHttpClient>(cliente =>
    {
        cliente.BaseAddress = urlEstoque;
        cliente.Timeout = Timeout.InfiniteTimeSpan;
    })
    .SetHandlerLifetime(TimeSpan.FromMinutes(5));

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services
    .AddControllers()
    .ConfigureApiBehaviorOptions(opcoes =>
    {
        opcoes.InvalidModelStateResponseFactory = contexto =>
            ApiProblemDetails.DoModelState(contexto.HttpContext, contexto.ModelState);
    });

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(opcoes =>
    {
        opcoes.MapInboundClaims = false;
        opcoes.SaveToken = false;
        opcoes.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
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

builder.Services.AddAuthorization(opcoes =>
{
    opcoes.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    opcoes.AddPolicy(GatewayAuthSettings.NomePolitica, politica =>
        politica.RequireAssertion(autenticacaoGateway.Corresponde));
});

builder.Services.AddOpenTelemetry()
    .ConfigureResource(recurso => recurso.AddService("faturamento-service"))
    .WithTracing(rastreamento =>
    {
        rastreamento
            .AddAspNetCoreInstrumentation(opcoes =>
                opcoes.Filter = contexto => contexto.Request.Path != "/metrics")
            .AddHttpClientInstrumentation()
            .AddNpgsql();
        if (endpointOtlp is not null)
        {
            rastreamento.AddOtlpExporter(opcoes => opcoes.Endpoint = endpointOtlp);
        }
    })
    .WithMetrics(metricas =>
    {
        metricas
            .AddAspNetCoreInstrumentation()
            .AddMeter("Npgsql", EstoqueResiliencePolicy.NomeMedidor)
            .AddPrometheusExporter();
        if (endpointOtlp is not null)
        {
            metricas.AddOtlpExporter(opcoes => opcoes.Endpoint = endpointOtlp);
        }
    });

var origensPermitidas = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(opcoes =>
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

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages(async contextoStatus =>
{
    var resposta = contextoStatus.HttpContext.Response;
    if (resposta.HasStarted || resposta.ContentLength.HasValue || !string.IsNullOrEmpty(resposta.ContentType))
    {
        return;
    }

    var (titulo, detalhe, codigoErro) = resposta.StatusCode switch
    {
        StatusCodes.Status404NotFound =>
            ("Rota não encontrada", "A rota solicitada não existe.", "route.not_found"),
        StatusCodes.Status405MethodNotAllowed =>
            ("Método não permitido", "O método HTTP não é permitido para esta rota.", "route.method_not_allowed"),
        _ => ("Falha na requisição", "A requisição não pôde ser processada.", "request.failed"),
    };

    await ApiProblemDetails.EscreverAsync(
        contextoStatus.HttpContext,
        resposta.StatusCode,
        titulo,
        detalhe,
        codigoErro).ConfigureAwait(false);
});
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapPrometheusScrapingEndpoint()
    .RequireAuthorization(GatewayAuthSettings.NomePolitica);

app.Run();

return 0;

static async Task<int> ExecutarHealthCheckContainerAsync()
{
    try
    {
        using var cliente = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var resposta = await cliente.GetAsync(
            "http://127.0.0.1:8080/health",
            HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return resposta.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        return 1;
    }
    catch (TaskCanceledException)
    {
        return 1;
    }
}

static Uri? ResolverEndpointOtlpOpcional(IConfiguration configuracao)
{
    var valor = configuracao["OTEL_EXPORTER_OTLP_ENDPOINT"];
    if (string.IsNullOrWhiteSpace(valor))
    {
        return null;
    }

    if (!Uri.TryCreate(valor, UriKind.Absolute, out var endpoint) ||
        (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException(
            "OTEL_EXPORTER_OTLP_ENDPOINT deve ser uma URL absoluta HTTP ou HTTPS.");
    }

    return endpoint;
}

public partial class Program;
