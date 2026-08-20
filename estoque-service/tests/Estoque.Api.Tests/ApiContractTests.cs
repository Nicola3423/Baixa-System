using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Estoque.Api.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Estoque.Api.Tests;

public sealed class ApiContractTests : IClassFixture<EstoqueApiFactory>
{
    private readonly EstoqueApiFactory _factory;
    private readonly HttpClient _client;

    public ApiContractTests(EstoqueApiFactory factory)
    {
        _factory = factory;
        factory.ResetFakes();
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add(
            GatewayAuthSettings.HeaderName,
            EstoqueApiFactory.GatewayServiceToken);
    }

    [Fact]
    public async Task Health_IsAnonymousAndIndependentFromDependencies()
    {
        _factory.DatabaseProbe.IsReady = false;
        _factory.RedisProbe.IsReady = false;

        using var directClient = _factory.CreateClient();
        var response = await directClient.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Metrics_RequiresGatewayTokenAndIsPrometheusCompatible()
    {
        var response = await _client.GetAsync("/metrics");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("target_info", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metrics_RejectsRequestsWithoutGatewayToken()
    {
        using var directClient = _factory.CreateClient();

        var response = await directClient.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Ready_DegradesGracefullyWhenOptionalRedisIsUnavailable()
    {
        _factory.DatabaseProbe.IsReady = true;
        _factory.RedisProbe.IsReady = false;

        var response = await _client.GetAsync("/ready");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        Assert.Equal("degraded", body.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task AuthValidation_RequiresJwtAndReturnsNoContentForValidJwt()
    {
        using var directClient = _factory.CreateClient();
        var unauthorized = await directClient.GetAsync("/api/internal/auth/validate");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/internal/auth/validate");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
        var authorized = await directClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, authorized.StatusCode);
    }

    [Fact]
    public async Task Ready_ReturnsOkOnlyWhenBothDependenciesAreReady()
    {
        using var directClient = _factory.CreateClient();
        var response = await directClient.GetAsync("/ready");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", body.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("ok", body.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task Ready_MapsProbeExceptionToServiceUnavailable()
    {
        _factory.DatabaseProbe.ExceptionToThrow = new InvalidOperationException("probe failure");

        var response = await _client.GetAsync("/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ProtectedRoute_ReturnsRfc7807WhenTokenIsMissing()
    {
        var response = await _client.GetAsync("/api/produtos");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("auth.unauthorized", body.GetProperty("errorCode").GetString());
        Assert.True(response.Headers.Contains("X-Correlation-ID"));
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.Select(value => value.Scheme));
    }

    [Fact]
    public async Task BusinessRoute_RejectsDirectJwtWithoutValidGatewayToken()
    {
        using var directClient = _factory.CreateClient();
        using var missingHeader = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
        missingHeader.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken());

        var missingResponse = await directClient.SendAsync(missingHeader);

        Assert.Equal(HttpStatusCode.Forbidden, missingResponse.StatusCode);
        Assert.Equal(
            "application/problem+json",
            missingResponse.Content.Headers.ContentType?.MediaType);

        using var wrongHeader = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
        wrongHeader.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken());
        wrongHeader.Headers.Add(GatewayAuthSettings.HeaderName, new string('x', 48));

        var wrongResponse = await directClient.SendAsync(wrongHeader);

        Assert.Equal(HttpStatusCode.Forbidden, wrongResponse.StatusCode);
    }

    [Fact]
    public void GatewaySettings_RejectShortAndProductionPlaceholderTokens()
    {
        Assert.Throws<InvalidOperationException>(() =>
            GatewayAuthSettings.Create("too-short", isProduction: false));
        Assert.Throws<InvalidOperationException>(() =>
            GatewayAuthSettings.Create(
                "production-change-me-gateway-token-123456",
                isProduction: true));
    }

    [Fact]
    public async Task CorrelationId_IsPreservedForAValidValue()
    {
        const string correlationId = "test-request:123";
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Correlation-ID", correlationId);

        var response = await _client.SendAsync(request);

        Assert.Equal(correlationId, response.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task CorrelationId_ReplacesAnUnsafeValue()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", "unsafe value\r\n");

        var response = await _client.SendAsync(request);
        var returned = response.Headers.GetValues("X-Correlation-ID").Single();

        Assert.NotEqual("unsafe value\r\n", returned);
        Assert.Matches("^[A-Fa-f0-9]{32}$", returned);
    }

    [Fact]
    public async Task CorsPreflightAllowsConfiguredFrontendAndExposesCorrelationHeader()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/produtos");
        request.Headers.Add("Origin", "http://localhost:4200");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(
            "http://localhost:4200",
            response.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var actualRequest = new HttpRequestMessage(HttpMethod.Get, "/health");
        actualRequest.Headers.Add("Origin", "http://localhost:4200");
        var actualResponse = await _client.SendAsync(actualRequest);
        Assert.Contains(
            "X-Correlation-ID",
            actualResponse.Headers.GetValues("Access-Control-Expose-Headers").Single(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Create_WithValidJwtReturnsCreatedProduct()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/produtos")
        {
            Content = JsonContent.Create(new
            {
                codigo = "SKU-HTTP",
                descricao = "Produto HTTP",
                saldo = 5,
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("SKU-HTTP", body.GetProperty("codigo").GetString());
        Assert.Equal(1, body.GetProperty("version").GetInt64());
        Assert.NotNull(_factory.Repository.CreatedProduct);
        Assert.NotNull(response.Headers.Location);
        Assert.False(response.Headers.Location!.IsAbsoluteUri);
    }

    [Fact]
    public async Task Create_WithInvalidBodyReturnsValidationProblemDetails()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/produtos")
        {
            Content = JsonContent.Create(new { codigo = "", descricao = "", saldo = -1 }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("request.validation", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task MalformedJson_ReturnsValidationProblemDetails()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/produtos")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("request.validation", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task UnknownRoute_ReturnsRfc7807()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/route-that-does-not-exist");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("route.not_found", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task ExpiredJwt_ReturnsUnauthorizedProblemDetails()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            CreateToken(expires: DateTime.UtcNow.AddMinutes(-1)));

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("auth.unauthorized", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task JwtWithWrongIssuerAudienceOrSignatureIsRejected()
    {
        var tokens = new[]
        {
            CreateToken(issuer: "wrong-issuer"),
            CreateToken(audience: "wrong-audience"),
            CreateToken(secret: "different-test-secret-with-at-least-32-bytes-123456"),
            CreateUnsignedToken(),
        };

        foreach (var token in tokens)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task DebitMapsInsufficientStockToUnprocessableEntity()
    {
        _factory.Repository.UpdateSaldoResult =
            Estoque.Domain.Common.Result<Estoque.Domain.Entities.Produto>.Failure(
                Estoque.Domain.Common.Errors.InsufficientStock);
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/produtos/{Guid.NewGuid():D}/saldo")
        {
            Content = JsonContent.Create(new { quantidade = 5, expectedVersion = 1 }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("produto.insufficient_stock", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task DatabaseTimeoutMapsToServiceUnavailableWithRetryAfter()
    {
        _factory.Repository.UpdateSaldoResult =
            Estoque.Domain.Common.Result<Estoque.Domain.Entities.Produto>.Failure(
                Estoque.Domain.Common.Errors.DatabaseTimeout);
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/produtos/{Guid.NewGuid():D}/saldo")
        {
            Content = JsonContent.Create(new { quantidade = 1, expectedVersion = 1 }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task ResolveProducts_RejectsJwtWithoutBillingServiceToken()
    {
        using var request = CreateResolveProductsRequest([Guid.NewGuid()]);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(_factory.Repository.LastResolvedIds);
    }

    [Fact]
    public async Task ResolveProducts_ReturnsAuthoritativeMetadataInRequestedOrder()
    {
        var now = DateTimeOffset.UtcNow;
        var first = Estoque.Domain.Entities.Produto.Restore(
            Guid.NewGuid(), "SKU-B", "Produto B", 9, 2, now, now, null).Value!;
        var second = Estoque.Domain.Entities.Produto.Restore(
            Guid.NewGuid(), "SKU-A", "Produto A", 3, 5, now, now, null).Value!;
        _factory.Repository.ResolveResult =
            Estoque.Domain.Common.Result<IReadOnlyList<Estoque.Domain.Entities.Produto>>.Success(
                [first, second]);
        using var request = CreateResolveProductsRequest([first.Id, second.Id]);
        request.Headers.Add("X-Service-Token", EstoqueApiFactory.BillingServiceToken);
        request.Headers.Add("X-Correlation-ID", "resolve-products:test");

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("resolve-products:test", response.Headers.GetValues("X-Correlation-ID").Single());
        Assert.Equal(first.Id, body.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal("SKU-B", body.GetProperty("items")[0].GetProperty("codigo").GetString());
        Assert.Equal(second.Id, body.GetProperty("items")[1].GetProperty("id").GetGuid());
        Assert.Equal([first.Id, second.Id], _factory.Repository.LastResolvedIds);
    }

    [Fact]
    public async Task BatchDebit_RequiresJwtBeforeExecutingTheOperation()
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/internal/estoque/baixas")
        {
            Content = JsonContent.Create(new
            {
                operacaoId = Guid.NewGuid(),
                itens = new[] { new { produtoId = Guid.NewGuid(), quantidade = 1 } },
            }),
        };
        request.Headers.Add("Idempotency-Key", "nf-impressao:unauthorized");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(_factory.BaixaRepository.LastOperationId);
    }

    [Fact]
    public async Task BatchDebit_RejectsPublicJwtWithoutBillingServiceToken()
    {
        using var request = CreateBatchDebitRequest(Guid.NewGuid(), Guid.NewGuid(), 1);
        request.Headers.Add("Idempotency-Key", "public-client-cannot-debit");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(_factory.BaixaRepository.LastOperationId);
    }

    [Fact]
    public async Task BatchDebit_RequiresExactlyOneIdempotencyKey()
    {
        using var request = CreateBatchDebitRequest(Guid.NewGuid(), Guid.NewGuid(), 1);
        request.Headers.Add("X-Service-Token", EstoqueApiFactory.BillingServiceToken);

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency.invalid_key", body.GetProperty("errorCode").GetString());
        Assert.Null(_factory.BaixaRepository.LastOperationId);
    }

    [Fact]
    public async Task BatchDebit_ReturnsReceiptAndForwardsNormalizedRequest()
    {
        var operationId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        using var request = CreateBatchDebitRequest(operationId, productId, 2);
        request.Headers.Add("X-Service-Token", EstoqueApiFactory.BillingServiceToken);
        request.Headers.Add("Idempotency-Key", $"nf-impressao:{operationId:D}");

        using var directClient = _factory.CreateClient();
        var response = await directClient.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(operationId, body.GetProperty("operacaoId").GetGuid());
        Assert.False(body.GetProperty("replayed").GetBoolean());
        Assert.Equal($"nf-impressao:{operationId:D}", _factory.BaixaRepository.LastIdempotencyKey);
        var forwarded = Assert.Single(_factory.BaixaRepository.LastItems!);
        Assert.Equal(new Estoque.Domain.Entities.BaixaEstoqueItem(productId, 2), forwarded);
    }

    [Fact]
    public async Task BatchDebit_MapsIdempotencyPayloadConflictToRfc7807()
    {
        _factory.BaixaRepository.ResultToReturn =
            Estoque.Domain.Common.Result<Estoque.Domain.Entities.BaixaEstoqueResultado>.Failure(
                Estoque.Domain.Common.Errors.IdempotencyConflict);
        using var request = CreateBatchDebitRequest(Guid.NewGuid(), Guid.NewGuid(), 1);
        request.Headers.Add("X-Service-Token", EstoqueApiFactory.BillingServiceToken);
        request.Headers.Add("Idempotency-Key", "already-used");

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("idempotency.payload_conflict", body.GetProperty("errorCode").GetString());
        Assert.True(body.TryGetProperty("correlationId", out _));
    }

    private static HttpRequestMessage CreateBatchDebitRequest(
        Guid operationId,
        Guid productId,
        int quantity)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/internal/estoque/baixas")
        {
            Content = JsonContent.Create(new
            {
                operacaoId = operationId,
                itens = new[] { new { produtoId = productId, quantidade = quantity } },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
        return request;
    }

    private static HttpRequestMessage CreateResolveProductsRequest(IReadOnlyCollection<Guid> ids)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/internal/produtos/resolver")
        {
            Content = JsonContent.Create(new { produtoIds = ids }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
        return request;
    }

    private static string CreateToken(
        string? issuer = null,
        string? audience = null,
        string? secret = null,
        DateTime? expires = null)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret ?? EstoqueApiFactory.Secret)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer ?? EstoqueApiFactory.Issuer,
            audience ?? EstoqueApiFactory.Audience,
            [new Claim("sub", "integration-test")],
            notBefore: expires.HasValue && expires.Value <= DateTime.UtcNow
                ? expires.Value.AddMinutes(-5)
                : DateTime.UtcNow.AddMinutes(-1),
            expires: expires ?? DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string CreateUnsignedToken()
    {
        var token = new JwtSecurityToken(
            EstoqueApiFactory.Issuer,
            EstoqueApiFactory.Audience,
            [new Claim("sub", "integration-test")],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(5));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
