using Estoque.Api.Health;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Estoque.Api.Controllers;

[ApiController]
[AllowAnonymous]
public sealed class HealthController : ControllerBase
{
    private static readonly TimeSpan TempoLimiteProntidao = TimeSpan.FromSeconds(5);
    private readonly IDatabaseReadinessProbe _bancoDados;
    private readonly IRedisReadinessProbe _redis;
    private readonly IRabbitMqReadinessProbe _rabbitMq;
    private readonly ILogger<HealthController> _logger;

    public HealthController(
        IDatabaseReadinessProbe bancoDados,
        IRedisReadinessProbe redis,
        IRabbitMqReadinessProbe rabbitMq,
        ILogger<HealthController> logger)
    {
        _bancoDados = bancoDados;
        _redis = redis;
        _rabbitMq = rabbitMq;
        _logger = logger;
    }

    [HttpGet("/health")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Saude()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            status = "ok",
            service = "estoque-service",
        });
    }

    [HttpGet("/ready")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Prontidao(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TempoLimiteProntidao);

        var tarefaBanco = VerificarComSegurancaAsync("postgresql", _bancoDados.VerificarAsync, tempoLimite.Token);
        var tarefaRedis = VerificarComSegurancaAsync("redis", _redis.VerificarAsync, tempoLimite.Token);
        var tarefaRabbitMq = VerificarComSegurancaAsync("rabbitmq", _rabbitMq.VerificarAsync, tempoLimite.Token);
        await Task.WhenAll(tarefaBanco, tarefaRedis, tarefaRabbitMq).ConfigureAwait(false);

        var bancoPronto = await tarefaBanco.ConfigureAwait(false);
        var redisPronto = await tarefaRedis.ConfigureAwait(false);
        var rabbitMqPronto = await tarefaRabbitMq.ConfigureAwait(false);

        var degradadas = new List<string>();
        if (!redisPronto)
        {
            degradadas.Add("redis");
        }

        if (!rabbitMqPronto)
        {
            degradadas.Add("rabbitmq");
        }

        if (bancoPronto)
        {
            return Ok(new
            {
                status = degradadas.Count == 0 ? "ok" : "degraded",
                checks = new
                {
                    database = "ok",
                    redis = redisPronto ? "ok" : "degraded",
                    rabbitmq = rabbitMqPronto ? "ok" : "degraded",
                },
                degradedDependencies = degradadas.ToArray(),
            });
        }

        var problema = new ProblemDetails
        {
            Type = "urn:problem:estoque:service:not-ready",
            Title = "Serviço indisponível",
            Status = StatusCodes.Status503ServiceUnavailable,
            Detail = "A dependência obrigatória PostgreSQL não está disponível.",
            Instance = Request.Path,
        };
        problema.Extensions["errorCode"] = "service.not_ready";
        problema.Extensions["correlationId"] = HttpContext.TraceIdentifier;
        problema.Extensions["checks"] = new
        {
            database = bancoPronto ? "ok" : "error",
            redis = redisPronto ? "ok" : "degraded",
            rabbitmq = rabbitMqPronto ? "ok" : "degraded",
        };
        Response.Headers.RetryAfter = "5";

        return new ObjectResult(problema)
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable,
            ContentTypes = { "application/problem+json" },
        };
    }

    private async Task<bool> VerificarComSegurancaAsync(
        string dependencia,
        Func<CancellationToken, Task<bool>> verificacao,
        CancellationToken cancellationToken)
    {
        try
        {
            return await verificacao(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "Verificação de prontidão expirou ou foi cancelada. Dependency={Dependency}",
                dependencia);
            return false;
        }
        catch (Exception excecao)
        {
            _logger.LogWarning(
                "Falha na verificação de prontidão. Dependency={Dependency} ExceptionType={ExceptionType}",
                dependencia,
                excecao.GetType().Name);
            return false;
        }
    }
}
