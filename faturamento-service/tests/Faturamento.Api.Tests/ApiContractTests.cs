using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Faturamento.Application.DTOs;
using Faturamento.Api.Configuration;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Microsoft.IdentityModel.Tokens;
using DomainErrors = Faturamento.Domain.Common.Errors;

namespace Faturamento.Api.Tests;

public sealed class ApiContractTests : IClassFixture<FaturamentoApiFactory>
{
    private readonly FaturamentoApiFactory _factory;
    private readonly HttpClient _client;

    public ApiContractTests(FaturamentoApiFactory factory)
    {
        _factory = factory;
        factory.ResetFakes();
        _client = factory.CreateClient();
        _client.DefaultRequestHeaders.Add(
            GatewayAuthSettings.HeaderName,
            FaturamentoApiFactory.GatewayServiceToken);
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
        _factory.RedisProbe.IsReady = false;

        var response = await _client.GetAsync("/ready");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("degraded", body.GetProperty("status").GetString());
        Assert.Equal("ok", body.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("degraded", body.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task Ready_ReturnsServiceUnavailableWhenDatabaseIsUnavailable()
    {
        _factory.DatabaseProbe.IsReady = false;

        var response = await _client.GetAsync("/ready");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("service.not_ready", body.GetProperty("errorCode").GetString());
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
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
    public async Task Printing_ReturnsRfc7807WhenTokenIsMissing()
    {
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: false, addKey: true);

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("auth.unauthorized", body.GetProperty("errorCode").GetString());
        Assert.True(response.Headers.Contains("X-Correlation-ID"));
        Assert.Equal(0, _factory.UseCase.CallCount);
    }

    [Fact]
    public async Task BusinessRoute_RejectsDirectJwtWithoutValidGatewayToken()
    {
        using var directClient = _factory.CreateClient();
        using var missingHeader = new HttpRequestMessage(HttpMethod.Get, "/api/notas");
        missingHeader.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CreateToken());

        var missingResponse = await directClient.SendAsync(missingHeader);

        Assert.Equal(HttpStatusCode.Forbidden, missingResponse.StatusCode);
        Assert.Equal(
            "application/problem+json",
            missingResponse.Content.Headers.ContentType?.MediaType);

        using var wrongHeader = new HttpRequestMessage(HttpMethod.Get, "/api/notas");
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
    public async Task CreateNote_ReturnsCreatedContract()
    {
        var productId = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notas")
        {
            Content = JsonContent.Create(new
            {
                itens = new[]
                {
                    new
                    {
                        produtoId = productId,
                        quantidade = 2,
                    },
                },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("ABERTA", body.GetProperty("status").GetString());
        Assert.Equal(101, body.GetProperty("numero").GetInt64());
        Assert.Equal(productId, body.GetProperty("itens")[0].GetProperty("produtoId").GetGuid());
        Assert.Equal("SKU-AUTH-1", body.GetProperty("itens")[0].GetProperty("produtoCodigo").GetString());
        Assert.Equal(
            "Produto autoritativo 1",
            body.GetProperty("itens")[0].GetProperty("produtoDescricao").GetString());
        Assert.Equal([productId], _factory.EstoqueClient.LastResolvedIds);
        Assert.Equal(
            $"Bearer {request.Headers.Authorization!.Parameter}",
            _factory.EstoqueClient.LastAuthorization);
        Assert.StartsWith("/api/notas/", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task CreateNote_RejectsDuplicateProducts()
    {
        var productId = Guid.NewGuid();
        var duplicatedItem = new
        {
            produtoId = productId,
            quantidade = 1,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notas")
        {
            Content = JsonContent.Create(new { itens = new[] { duplicatedItem, duplicatedItem } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("nota.duplicate_product", body.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.EstoqueClient.ResolveCalls);
    }

    [Fact]
    public async Task CreateNote_DoesNotPersistWhenStockRejectsAProduct()
    {
        _factory.EstoqueClient.ResultToReturn =
            Result<IReadOnlyList<ProdutoSnapshot>>.Failure(DomainErrors.StockProductNotFound);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/notas")
        {
            Content = JsonContent.Create(new
            {
                itens = new[] { new { produtoId = Guid.NewGuid(), quantidade = 1 } },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
        request.Headers.Add("X-Correlation-ID", "create-stock-failure:123");

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("estoque.product_not_found", body.GetProperty("errorCode").GetString());
        Assert.Null(_factory.NotaRepository.LastItems);
        Assert.Equal("create-stock-failure:123", _factory.EstoqueClient.LastCorrelationId);
        Assert.Equal(
            $"Bearer {request.Headers.Authorization!.Parameter}",
            _factory.EstoqueClient.LastAuthorization);
    }

    [Fact]
    public async Task ListNotes_DecodesKeysetCursorAndReturnsNextCursor()
    {
        var invoices = Enumerable.Range(0, 3)
            .Select(index => FakeNotaRepository.CreateInvoice(numero: 30 - index).Value!)
            .ToArray();
        _factory.NotaRepository.ListResult =
            Result<IReadOnlyList<Faturamento.Domain.Entities.NotaFiscal>>.Success(invoices);

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/notas?limit=2&cursor={Uri.EscapeDataString(NotaCursorCodec.Encode(50))}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
        Assert.True(body.GetProperty("hasMore").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("nextCursor").GetString()));
        Assert.Equal(50, _factory.NotaRepository.LastBeforeNumero);
        Assert.Equal(3, _factory.NotaRepository.LastTake);
    }

    [Fact]
    public async Task GetNote_ReturnsNotFoundAsRfc7807()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/notas/{Guid.NewGuid():D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("nota.not_found", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task UpdateNote_MapsClosedInvoiceToConflict()
    {
        _factory.NotaRepository.MutationResult =
            Result<Faturamento.Domain.Entities.NotaFiscal>.Failure(
                DomainErrors.InvoiceClosedImmutable);
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/notas/{Guid.NewGuid():D}")
        {
            Content = JsonContent.Create(new
            {
                itens = new[]
                {
                    new
                    {
                        produtoId = Guid.NewGuid(),
                        quantidade = 1,
                    },
                },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task DeleteNote_ReturnsNoContent()
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/notas/{Guid.NewGuid():D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Printing_RejectsExpiredOrInvalidlySignedJwt()
    {
        var tokens = new[]
        {
            CreateToken(expires: DateTime.UtcNow.AddMinutes(-1)),
            CreateToken(secret: "different-test-secret-with-at-least-32-bytes-123456"),
            CreateToken(issuer: "another-issuer"),
            CreateToken(audience: "another-audience"),
        };

        foreach (var token in tokens)
        {
            using var request = CreatePrintRequest(Guid.NewGuid(), addToken: false, addKey: true);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(0, _factory.UseCase.CallCount);
    }

    [Fact]
    public async Task Printing_RequiresIdempotencyKey()
    {
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: false);

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("idempotency.key_required", body.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.UseCase.CallCount);
    }

    [Theory]
    [InlineData("", "idempotency.key_required")]
    [InlineData("   ", "idempotency.invalid_key")]
    public async Task Printing_RejectsBlankIdempotencyKey(string key, string expectedErrorCode)
    {
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: false);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key);

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expectedErrorCode, body.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.UseCase.CallCount);
    }

    [Fact]
    public async Task Printing_RejectsMultipleIdempotencyKeys()
    {
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: false);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", ["first", "second"]);

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency.invalid_key", body.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.UseCase.CallCount);
    }

    [Fact]
    public async Task Printing_RejectsOversizedIdempotencyKey()
    {
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: false);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", new string('k', 256));

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency.invalid_key", body.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.UseCase.CallCount);
    }

    [Fact]
    public async Task Printing_MapsStockFailureToFriendlyServiceUnavailable()
    {
        _factory.UseCase.Result =
            Result<ImprimirNotaResult>.Failure(DomainErrors.StockUnavailable);
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: true);

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("estoque.unavailable", body.GetProperty("errorCode").GetString());
        Assert.Contains("permanece aberta", body.GetProperty("detail").GetString());
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
    }

    [Theory]
    [InlineData("/notas/{0}/imprimir")]
    [InlineData("/api/notas/{0}/imprimir")]
    public async Task Printing_PropagatesCorrelationAuthorizationAndKey(string routeTemplate)
    {
        var notaId = Guid.NewGuid();
        var route = string.Format(routeTemplate, notaId.ToString("D"));
        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        var token = CreateToken();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Idempotency-Key", "print-request-123");
        request.Headers.Add("X-Correlation-ID", "billing-test:123");

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("FECHADA", body.GetProperty("status").GetString());
        Assert.Equal("billing-test:123", _factory.UseCase.CorrelationId);
        Assert.Equal("print-request-123", _factory.UseCase.IdempotencyKey);
        Assert.Equal($"Bearer {token}", _factory.UseCase.Authorization);
        Assert.Equal("billing-test:123", response.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task Printing_ReplayIsExplicitInResponseHeader()
    {
        _factory.UseCase.Result = FakeImprimirNotaUseCase.Success(replayed: true);
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: true);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("true", response.Headers.GetValues("Idempotency-Replayed").Single());
    }

    [Fact]
    public async Task Printing_ReplacesUnsafeCorrelationIdBeforeCallingUseCase()
    {
        using var request = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: true);
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", "unsafe value");

        var response = await _client.SendAsync(request);
        var returned = response.Headers.GetValues("X-Correlation-ID").Single();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual("unsafe value", returned);
        Assert.Equal(returned, _factory.UseCase.CorrelationId);
        Assert.Matches("^[A-Fa-f0-9]{32}$", returned);
    }

    [Fact]
    public async Task Cors_AllowsIdempotencyHeaderAndExposesTracingHeaders()
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, $"/notas/{Guid.NewGuid():D}/imprimir");
        preflight.Headers.Add("Origin", "http://localhost:4200");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add(
            "Access-Control-Request-Headers",
            "authorization,content-type,idempotency-key,x-correlation-id");

        var preflightResponse = await _client.SendAsync(preflight);

        Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
        using var actual = CreatePrintRequest(Guid.NewGuid(), addToken: true, addKey: true);
        actual.Headers.Add("Origin", "http://localhost:4200");
        var response = await _client.SendAsync(actual);
        var exposed = response.Headers.GetValues("Access-Control-Expose-Headers").Single();
        Assert.Contains("X-Correlation-ID", exposed, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Idempotency-Replayed", exposed, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage CreatePrintRequest(
        Guid notaId,
        bool addToken,
        bool addKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/notas/{notaId:D}/imprimir");
        if (addToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
        }

        if (addKey)
        {
            request.Headers.Add("Idempotency-Key", "print-request-123");
        }

        return request;
    }

    private static string CreateToken(
        string? issuer = null,
        string? audience = null,
        string? secret = null,
        DateTime? expires = null)
    {
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret ?? FaturamentoApiFactory.Secret)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer ?? FaturamentoApiFactory.Issuer,
            audience ?? FaturamentoApiFactory.Audience,
            [new Claim("sub", "integration-test")],
            notBefore: expires.HasValue && expires.Value <= DateTime.UtcNow
                ? expires.Value.AddMinutes(-5)
                : DateTime.UtcNow.AddMinutes(-1),
            expires: expires ?? DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
