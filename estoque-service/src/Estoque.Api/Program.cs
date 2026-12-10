using System.Text;
using Estoque.Api.Configuration;
using Estoque.Api.Errors;
using Estoque.Api.Health;
using Estoque.Api.Middleware;
using Estoque.Application.UseCases;
using Estoque.Domain.Repositories;
using Estoque.Infrastructure.Cache;
using Estoque.Infrastructure.Persistence;
using Estoque.Infrastructure.Repositories;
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
builder.Logging.AddJsonConsole(opcoes =>
{
    opcoes.IncludeScopes = true;
    opcoes.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    opcoes.UseUtcTimestamp = true;
});

var stringConexaoPostgres = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres é obrigatório.");
var stringConexaoRedis = builder.Configuration["Redis:ConnectionString"]
    ?? throw new InvalidOperationException("Redis:ConnectionString é obrigatório.");
var jwt = JwtSettings.DaConfiguracao(builder.Configuration, builder.Environment);
var autenticacaoGateway = GatewayAuthSettings.DaConfiguracao(
    builder.Configuration,
    builder.Environment);
var autenticacaoServico = ServiceAuthSettings.DaConfiguracao(
    builder.Configuration,
    builder.Environment);
var endpointOtlp = ResolverEndpointOtlpOpcional(builder.Configuration);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => DatabaseManager.Criar(stringConexaoPostgres));
builder.Services.AddDbContext<EstoqueDbContext>((servicos, opcoes) =>
    opcoes.UseNpgsql(
        servicos.GetRequiredService<DatabaseManager>().FonteDados,
        postgres => postgres.CommandTimeout(5)));
builder.Services.AddSingleton(_ => new RedisConnectionManager(stringConexaoRedis));
builder.Services.AddScoped<IProdutoRepository, EfProdutoRepository>();
builder.Services.AddScoped<IEstoqueBaixaRepository, EfEstoqueBaixaRepository>();
builder.Services.AddScoped<ProdutoUseCases>();
builder.Services.AddScoped<BaixaEstoqueUseCases>();
builder.Services.AddSingleton<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
builder.Services.AddSingleton<IRedisReadinessProbe, RedisReadinessProbe>();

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
    opcoes.AddPolicy(ServiceAuthSettings.PoliticaFaturamento, politica =>
    {
        politica.RequireAuthenticatedUser();
        politica.RequireAssertion(autenticacaoServico.Corresponde);
    });
    opcoes.AddPolicy(GatewayAuthSettings.NomePolitica, politica =>
        politica.RequireAssertion(autenticacaoGateway.Corresponde));
});

builder.Services.AddOpenTelemetry()
    .ConfigureResource(recurso => recurso.AddService("estoque-service"))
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
            .AddMeter("Npgsql")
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
                .WithExposedHeaders(CorrelationIdMiddleware.NomeCabecalho);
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
            "OTEL_EXPORTER_OTLP_ENDPOINT deve ser uma URL HTTP ou HTTPS absoluta.");
    }

    return endpoint;
}

public partial class Program;
