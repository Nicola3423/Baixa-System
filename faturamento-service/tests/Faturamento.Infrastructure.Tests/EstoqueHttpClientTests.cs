using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Faturamento.Application.DTOs;
using Faturamento.Domain.Common;
using Faturamento.Infrastructure.HttpClients;
using Microsoft.Extensions.Logging.Abstractions;
using Polly.CircuitBreaker;

namespace Faturamento.Infrastructure.Tests;

public sealed class EstoqueHttpClientTests
{
    private static readonly EstoqueServiceCredentials Credentials =
        EstoqueServiceCredentials.Create("test-estoque-service-token-with-32-bytes-123456");

    [Theory]
    [InlineData("development-service-token-change-me-123456")]
    [InlineData("this-is-a-dev-only-token-placeholder-123456")]
    public void ServiceCredentials_RejectDevelopmentPlaceholdersInProduction(string token)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            EstoqueServiceCredentials.Create(token, isProduction: true));

        Assert.Contains("Production", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransientFailures_AreRetriedThreeTimesWith200400800Backoff()
    {
        var attempts = 0;
        using var handler = new DelegateHandler((_, _) =>
        {
            var current = Interlocked.Increment(ref attempts);
            return Task.FromResult(new HttpResponseMessage(
                current < 4 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        });
        var policy = CreatePolicy();
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);
        var stopwatch = Stopwatch.StartNew();

        var result = await client.BaixarAsync(
            Request(),
            "corr-retry",
            "Bearer token",
            CancellationToken.None);
        stopwatch.Stop();

        Assert.True(result.IsSuccess);
        Assert.Equal(4, attempts);
        Assert.Equal(
            [
                TimeSpan.FromMilliseconds(200),
                TimeSpan.FromMilliseconds(400),
                TimeSpan.FromMilliseconds(800),
            ],
            EstoqueResiliencePolicy.RetryDelays);
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(1_300),
            $"Expected the configured backoff, elapsed {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task UnprocessableEntity_IsNotRetriedOrCountedByCircuitBreaker()
    {
        var attempts = 0;
        using var handler = new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
        });
        var policy = CreatePolicy();
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);

        var result = await client.BaixarAsync(
            Request(),
            "corr-422",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(Errors.InsufficientStock, result.Error);
        Assert.Equal(1, attempts);
        Assert.Equal(CircuitState.Closed, policy.CircuitState);
    }

    [Fact]
    public async Task Request_PropagatesAuthorizationCorrelationAndIdempotencyHeaders()
    {
        CapturedRequest? captured = null;
        using var handler = new DelegateHandler(async (message, cancellationToken) =>
        {
            captured = new CapturedRequest(
                message.Method,
                message.RequestUri?.AbsolutePath,
                message.Headers.Authorization?.ToString(),
                message.Headers.GetValues(EstoqueHttpClient.CorrelationHeaderName).Single(),
                message.Headers.GetValues(EstoqueHttpClient.IdempotencyHeaderName).Single(),
                message.Headers.GetValues(EstoqueServiceCredentials.HeaderName).Single(),
                await message.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var policy = CreatePolicy();
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);
        var invoiceId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var request = new BaixaEstoqueRequest(
            invoiceId,
            $"nf-impressao:{invoiceId:D}",
            [new BaixaEstoqueItem(productId, 3)]);

        var result = await client.BaixarAsync(
            request,
            "corr-propagation:123",
            "Bearer service-token",
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.NotNull(captured);
        Assert.Equal(HttpMethod.Post, captured.Method);
        Assert.Equal(EstoqueHttpClient.DebitPath, captured.Path);
        Assert.Equal("Bearer service-token", captured.Authorization);
        Assert.Equal("corr-propagation:123", captured.CorrelationId);
        Assert.Equal($"nf-impressao:{invoiceId:D}", captured.IdempotencyKey);
        Assert.Equal(Credentials.Token, captured.ServiceToken);

        using var body = JsonDocument.Parse(captured.Body);
        Assert.Equal(invoiceId, body.RootElement.GetProperty("operacaoId").GetGuid());
        var item = Assert.Single(body.RootElement.GetProperty("itens").EnumerateArray());
        Assert.Equal(productId, item.GetProperty("produtoId").GetGuid());
        Assert.Equal(3, item.GetProperty("quantidade").GetInt32());
    }

    [Fact]
    public async Task ResolveProducts_UsesProtectedBatchContractAndMapsAuthoritativeMetadata()
    {
        HttpMethod? method = null;
        string? path = null;
        string? authorization = null;
        string? correlationId = null;
        string? serviceToken = null;
        string? requestBody = null;
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        using var handler = new DelegateHandler(async (message, cancellationToken) =>
        {
            method = message.Method;
            path = message.RequestUri?.AbsolutePath;
            authorization = message.Headers.Authorization?.ToString();
            correlationId = message.Headers.GetValues(EstoqueHttpClient.CorrelationHeaderName).Single();
            serviceToken = message.Headers.GetValues(EstoqueServiceCredentials.HeaderName).Single();
            requestBody = await message.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    items = new[]
                    {
                        new { id = firstId, codigo = "SKU-1", descricao = "Produto 1" },
                        new { id = secondId, codigo = "SKU-2", descricao = "Produto 2" },
                    },
                }),
            };
        });
        var policy = CreatePolicy();
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);

        var result = await client.ResolverProdutosAsync(
            [firstId, secondId],
            "corr-resolve:123",
            "Bearer user-jwt",
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal(EstoqueHttpClient.ResolveProductsPath, path);
        Assert.Equal("Bearer user-jwt", authorization);
        Assert.Equal("corr-resolve:123", correlationId);
        Assert.Equal(Credentials.Token, serviceToken);
        Assert.Equal([firstId, secondId], result.Value!.Select(item => item.Id));
        using var body = JsonDocument.Parse(requestBody!);
        Assert.Equal(firstId, body.RootElement.GetProperty("produtoIds")[0].GetGuid());
        Assert.Equal(secondId, body.RootElement.GetProperty("produtoIds")[1].GetGuid());
    }

    [Fact]
    public async Task ResolveProducts_NotFoundIsNotRetriedAndMapsDomainError()
    {
        var attempts = 0;
        using var handler = new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var policy = CreatePolicy();
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);

        var result = await client.ResolverProdutosAsync(
            [Guid.NewGuid()],
            "corr-not-found",
            "Bearer user-jwt",
            CancellationToken.None);

        Assert.Equal(Errors.StockProductNotFound, result.Error);
        Assert.Equal(1, attempts);
        Assert.Equal(CircuitState.Closed, policy.CircuitState);
    }

    [Fact]
    public async Task AttemptTimeout_IsRetriedAndMappedToStockTimeout()
    {
        var attempts = 0;
        using var handler = new DelegateHandler(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref attempts);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var policy = CreatePolicy(new EstoqueResilienceSettings(
            [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            TimeSpan.FromMilliseconds(25),
            TimeSpan.FromSeconds(5),
            EstoqueResiliencePolicy.FailuresBeforeBreaking));
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);

        var result = await client.BaixarAsync(
            Request(),
            "corr-timeout",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(Errors.StockTimeout, result.Error);
        Assert.Equal(4, attempts);
    }

    [Fact]
    public async Task CircuitBreaker_OpensAfterThreeExhaustedOperationsForThirtySeconds()
    {
        var attempts = 0;
        using var handler = new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref attempts);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        var settings = new EstoqueResilienceSettings(
            [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            TimeSpan.FromSeconds(1),
            EstoqueResiliencePolicy.BreakDuration,
            EstoqueResiliencePolicy.FailuresBeforeBreaking);
        var policy = CreatePolicy(settings);
        using var httpClient = CreateHttpClient(handler);
        var client = new EstoqueHttpClient(httpClient, policy, Credentials);

        for (var operation = 0; operation < EstoqueResiliencePolicy.FailuresBeforeBreaking; operation++)
        {
            var failure = await client.BaixarAsync(
                Request(),
                $"corr-circuit-{operation}",
                "Bearer token",
                CancellationToken.None);
            Assert.Equal(Errors.StockUnavailable, failure.Error);
        }

        Assert.Equal(CircuitState.Open, policy.CircuitState);
        Assert.Equal(12, attempts);

        var shortCircuited = await client.BaixarAsync(
            Request(),
            "corr-circuit-open",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(Errors.StockUnavailable, shortCircuited.Error);
        Assert.Equal(12, attempts);
        Assert.Equal(TimeSpan.FromSeconds(30), settings.BreakDuration);
    }

    private static EstoqueResiliencePolicy CreatePolicy(
        EstoqueResilienceSettings? settings = null) => new(
            NullLogger<EstoqueResiliencePolicy>.Instance,
            settings ?? EstoqueResilienceSettings.Default);

    private static HttpClient CreateHttpClient(HttpMessageHandler handler) => new(handler)
    {
        BaseAddress = new Uri("http://estoque.test"),
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static BaixaEstoqueRequest Request()
    {
        var invoiceId = Guid.NewGuid();
        return new BaixaEstoqueRequest(
            invoiceId,
            $"nf-impressao:{invoiceId:D}",
            [new BaixaEstoqueItem(Guid.NewGuid(), 1)]);
    }

    private sealed class DelegateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => sendAsync(request, cancellationToken);
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        string? Path,
        string? Authorization,
        string CorrelationId,
        string IdempotencyKey,
        string ServiceToken,
        string Body);
}
