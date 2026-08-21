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
    return await RunContainerHealthCheckAsync().ConfigureAwait(false);
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    options.UseUtcTimestamp = true;
});

var postgresConnectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.");
var redisConnectionString = builder.Configuration["Redis:ConnectionString"]
    ?? throw new InvalidOperationException("Redis:ConnectionString is required.");
var estoqueUrlValue = builder.Configuration["Services:EstoqueUrl"];
if (!Uri.TryCreate(estoqueUrlValue, UriKind.Absolute, out var estoqueUrl) ||
    (!string.Equals(estoqueUrl.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
     !string.Equals(estoqueUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
{
    throw new InvalidOperationException(
        "Services:EstoqueUrl must be an absolute HTTP or HTTPS URL.");
}

var jwt = JwtSettings.FromConfiguration(builder.Configuration, builder.Environment);
var gatewayAuth = GatewayAuthSettings.FromConfiguration(
    builder.Configuration,
    builder.Environment);
var estoqueCredentials = EstoqueServiceCredentials.Create(
    builder.Configuration["Services:EstoqueServiceToken"],
    builder.Environment.IsProduction());
var otlpEndpoint = ResolveOptionalOtlpEndpoint(builder.Configuration);

builder.Services.AddSingleton(_ => DatabaseManager.Create(postgresConnectionString));
builder.Services.AddDbContext<FaturamentoDbContext>((serviceProvider, options) =>
{
    var database = serviceProvider.GetRequiredService<DatabaseManager>();
    options.UseNpgsql(database.DataSource, npgsql =>
        npgsql.CommandTimeout(5));
});
builder.Services.AddSingleton<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
builder.Services.AddSingleton<IRedisReadinessProbe>(_ =>
    new RedisReadinessProbe(redisConnectionString));
builder.Services.AddScoped<IImpressaoRepository, NpgsqlImpressaoRepository>();
builder.Services.AddScoped<INotaRepository, EfNotaRepository>();
builder.Services.AddScoped<IImprimirNotaUseCase, ImprimirNotaUseCase>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<NotaUseCases>();
builder.Services.AddSingleton<EstoqueResiliencePolicy>();
builder.Services.AddSingleton(estoqueCredentials);
builder.Services
    .AddHttpClient<IEstoqueClient, EstoqueHttpClient>(client =>
    {
        client.BaseAddress = estoqueUrl;
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .SetHandlerLifetime(TimeSpan.FromMinutes(5));

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services
    .AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
            ApiProblemDetails.FromModelState(context.HttpContext, context.ModelState);
    });

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.SaveToken = false;
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Secret)),
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = jwt.ClockSkew,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        };
        options.Events = new JwtBearerEvents
        {
            OnChallenge = async context =>
            {
                if (context.Response.HasStarted)
                {
                    return;
                }

                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await ApiProblemDetails.WriteAsync(
                    context.HttpContext,
                    StatusCodes.Status401Unauthorized,
                    "Não autenticado",
                    "Um Bearer token válido é necessário para acessar este recurso.",
                    "auth.unauthorized").ConfigureAwait(false);
            },
            OnForbidden = context => ApiProblemDetails.WriteAsync(
                context.HttpContext,
                StatusCodes.Status403Forbidden,
                "Acesso negado",
                "O token não possui permissão para acessar este recurso.",
                "auth.forbidden"),
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    options.AddPolicy(GatewayAuthSettings.PolicyName, policy =>
        policy.RequireAssertion(gatewayAuth.Matches));
});

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("faturamento-service"))
    .WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation(options =>
                options.Filter = context => context.Request.Path != "/metrics")
            .AddHttpClientInstrumentation()
            .AddNpgsql();
        if (otlpEndpoint is not null)
        {
            tracing.AddOtlpExporter(options => options.Endpoint = otlpEndpoint);
        }
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddMeter("Npgsql", EstoqueResiliencePolicy.MeterName)
            .AddPrometheusExporter();
        if (otlpEndpoint is not null)
        {
            metrics.AddOtlpExporter(options => options.Endpoint = otlpEndpoint);
        }
    });

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .WithExposedHeaders(
                    CorrelationIdMiddleware.HeaderName,
                    "Idempotency-Replayed");
        }
    });
});

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages(async statusContext =>
{
    var response = statusContext.HttpContext.Response;
    if (response.HasStarted || response.ContentLength.HasValue || !string.IsNullOrEmpty(response.ContentType))
    {
        return;
    }

    var (title, detail, errorCode) = response.StatusCode switch
    {
        StatusCodes.Status404NotFound =>
            ("Rota não encontrada", "A rota solicitada não existe.", "route.not_found"),
        StatusCodes.Status405MethodNotAllowed =>
            ("Método não permitido", "O método HTTP não é permitido para esta rota.", "route.method_not_allowed"),
        _ => ("Falha na requisição", "A requisição não pôde ser processada.", "request.failed"),
    };

    await ApiProblemDetails.WriteAsync(
        statusContext.HttpContext,
        response.StatusCode,
        title,
        detail,
        errorCode).ConfigureAwait(false);
});
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapPrometheusScrapingEndpoint()
    .RequireAuthorization(GatewayAuthSettings.PolicyName);

app.Run();

return 0;

static async Task<int> RunContainerHealthCheckAsync()
{
    try
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        using var response = await client.GetAsync(
            "http://127.0.0.1:8080/health",
            HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? 0 : 1;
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

static Uri? ResolveOptionalOtlpEndpoint(IConfiguration configuration)
{
    var value = configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ||
        (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException(
            "OTEL_EXPORTER_OTLP_ENDPOINT must be an absolute HTTP or HTTPS URL.");
    }

    return endpoint;
}

public partial class Program;
