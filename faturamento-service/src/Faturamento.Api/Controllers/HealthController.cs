using Faturamento.Api.Errors;
using Faturamento.Api.Health;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Faturamento.Api.Controllers;

[ApiController]
[AllowAnonymous]
public sealed class HealthController : ControllerBase
{
    private static readonly TimeSpan ReadinessTimeout = TimeSpan.FromSeconds(5);
    private readonly IDatabaseReadinessProbe _database;
    private readonly IRedisReadinessProbe _redis;
    private readonly ILogger<HealthController> _logger;

    public HealthController(
        IDatabaseReadinessProbe database,
        IRedisReadinessProbe redis,
        ILogger<HealthController> logger)
    {
        _database = database;
        _redis = redis;
        _logger = logger;
    }

    [HttpGet("/health")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Health()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            status = "ok",
            service = "faturamento-service",
        });
    }

    [HttpGet("/ready")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReadinessTimeout);

        var databaseTask = CheckSafelyAsync("postgresql", _database.CheckAsync, timeout.Token);
        var redisTask = CheckSafelyAsync("redis", _redis.CheckAsync, timeout.Token);
        await Task.WhenAll(databaseTask, redisTask).ConfigureAwait(false);

        var databaseReady = await databaseTask.ConfigureAwait(false);
        var redisReady = await redisTask.ConfigureAwait(false);
        if (databaseReady)
        {
            return Ok(new
            {
                status = redisReady ? "ok" : "degraded",
                checks = new
                {
                    database = "ok",
                    redis = redisReady ? "ok" : "degraded",
                },
                degradedDependencies = redisReady ? Array.Empty<string>() : ["redis"],
            });
        }

        return ApiProblemDetails.CreateResult(
            HttpContext,
            StatusCodes.Status503ServiceUnavailable,
            "Serviço indisponível",
            "A dependência obrigatória PostgreSQL não está disponível.",
            "service.not_ready",
            retryAfterSeconds: 5,
            extensions: new Dictionary<string, object?>
            {
                ["checks"] = new
                {
                    database = databaseReady ? "ok" : "error",
                    redis = redisReady ? "ok" : "degraded",
                },
            });
    }

    private async Task<bool> CheckSafelyAsync(
        string dependency,
        Func<CancellationToken, Task<bool>> check,
        CancellationToken cancellationToken)
    {
        try
        {
            return await check(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "Readiness check timed out or was cancelled. Dependency={Dependency}",
                dependency);
            return false;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Readiness check failed. Dependency={Dependency} ExceptionType={ExceptionType}",
                dependency,
                exception.GetType().Name);
            return false;
        }
    }
}
