using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Estoque.Api.Configuration;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Microsoft.IdentityModel.Tokens;

namespace Estoque.Api.Tests;

public sealed class ApiContractTests : IClassFixture<EstoqueApiFactory>
{
    private readonly EstoqueApiFactory _fabrica;
    private readonly HttpClient _cliente;

    public ApiContractTests(EstoqueApiFactory fabrica)
    {
        _fabrica = fabrica;
        fabrica.ReiniciarFalsos();
        _cliente = fabrica.CreateClient();
        _cliente.DefaultRequestHeaders.Add(
            GatewayAuthSettings.NomeCabecalho,
            EstoqueApiFactory.TokenServicoGateway);
    }

    [Fact]
    public async Task Saude_EhAnonimaEIndependenteDeDependencias()
    {
        _fabrica.SondaBanco.EstaPronto = false;
        _fabrica.SondaRedis.EstaPronto = false;

        using var clienteDireto = _fabrica.CreateClient();
        var resposta = await clienteDireto.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("no-store", resposta.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Metricas_ExigeTokenGatewayECompativelComPrometheus()
    {
        var resposta = await _cliente.GetAsync("/metrics");
        var corpo = await resposta.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains("target_info", corpo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metricas_RejeitaRequisicoesSemTokenGateway()
    {
        using var clienteDireto = _fabrica.CreateClient();

        var resposta = await clienteDireto.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
    }

    [Fact]
    public async Task Prontidao_DegradaGraciosamenteQuandoRedisOpcionalIndisponivel()
    {
        _fabrica.SondaBanco.EstaPronto = true;
        _fabrica.SondaRedis.EstaPronto = false;

        var resposta = await _cliente.GetAsync("/ready");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("degraded", corpo.GetProperty("status").GetString());
        Assert.Equal("degraded", corpo.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task Prontidao_DegradaGraciosamenteQuandoRabbitMqIndisponivel()
    {
        _fabrica.SondaBanco.EstaPronto = true;
        _fabrica.SondaRedis.EstaPronto = true;
        _fabrica.SondaRabbitMq.EstaPronto = false;

        var resposta = await _cliente.GetAsync("/ready");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("degraded", corpo.GetProperty("status").GetString());
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("redis").GetString());
        Assert.Equal("degraded", corpo.GetProperty("checks").GetProperty("rabbitmq").GetString());
        Assert.Contains(
            "rabbitmq",
            corpo.GetProperty("degradedDependencies").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task ValidacaoAuth_ExigeJwtERetornaNoContentParaJwtValido()
    {
        using var clienteDireto = _fabrica.CreateClient();
        var naoAutorizado = await clienteDireto.GetAsync("/api/internal/auth/validate");
        Assert.Equal(HttpStatusCode.Unauthorized, naoAutorizado.StatusCode);

        using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/api/internal/auth/validate");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        var autorizado = await clienteDireto.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.NoContent, autorizado.StatusCode);
    }

    [Fact]
    public async Task Prontidao_RetornaOkQuandoAmbasDependenciasEstaoProntas()
    {
        using var clienteDireto = _fabrica.CreateClient();
        var resposta = await clienteDireto.GetAsync("/ready");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task Prontidao_MapeiaExcecaoDaSondaParaServiceUnavailable()
    {
        _fabrica.SondaBanco.ExcecaoLancar = new InvalidOperationException("falha na sonda");

        var resposta = await _cliente.GetAsync("/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task RotaProtegida_RetornaRfc7807QuandoTokenAusente()
    {
        var resposta = await _cliente.GetAsync("/api/produtos");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("auth.unauthorized", corpo.GetProperty("errorCode").GetString());
        Assert.True(resposta.Headers.Contains("X-Correlation-ID"));
        Assert.Contains("Bearer", resposta.Headers.WwwAuthenticate.Select(valor => valor.Scheme));
    }

    [Fact]
    public async Task RotaNegocio_RejeitaJwtDiretoSemTokenGatewayValido()
    {
        using var clienteDireto = _fabrica.CreateClient();
        using var semCabecalho = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
        semCabecalho.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CriarToken());

        var respostaSemCabecalho = await clienteDireto.SendAsync(semCabecalho);

        Assert.Equal(HttpStatusCode.Forbidden, respostaSemCabecalho.StatusCode);
        Assert.Equal(
            "application/problem+json",
            respostaSemCabecalho.Content.Headers.ContentType?.MediaType);

        using var cabecalhoInvalido = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
        cabecalhoInvalido.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CriarToken());
        cabecalhoInvalido.Headers.Add(GatewayAuthSettings.NomeCabecalho, new string('x', 48));

        var respostaInvalida = await clienteDireto.SendAsync(cabecalhoInvalido);

        Assert.Equal(HttpStatusCode.Forbidden, respostaInvalida.StatusCode);
    }

    [Fact]
    public void ConfiguracaoGateway_RejeitaTokensCurtosEPlaceholdersDeProducao()
    {
        Assert.Throws<InvalidOperationException>(() =>
            GatewayAuthSettings.Criar("too-short", ehProducao: false));
        Assert.Throws<InvalidOperationException>(() =>
            GatewayAuthSettings.Criar(
                "production-change-me-gateway-token-123456",
                ehProducao: true));
    }

    [Fact]
    public async Task CorrelationId_PreservaValorValido()
    {
        const string correlationId = "test-request:123";
        using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/health");
        requisicao.Headers.Add("X-Correlation-ID", correlationId);

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(correlationId, resposta.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task CorrelationId_SubstituiValorInseguro()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/health");
        requisicao.Headers.TryAddWithoutValidation("X-Correlation-ID", "unsafe value\r\n");

        var resposta = await _cliente.SendAsync(requisicao);
        var retornado = resposta.Headers.GetValues("X-Correlation-ID").Single();

        Assert.NotEqual("unsafe value\r\n", retornado);
        Assert.Matches("^[A-Fa-f0-9]{32}$", retornado);
    }

    [Fact]
    public async Task CorsPreflight_PermiteFrontendConfiguradoEExpoeCorrelationHeader()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Options, "/api/produtos");
        requisicao.Headers.Add("Origin", "http://localhost:4200");
        requisicao.Headers.Add("Access-Control-Request-Method", "POST");
        requisicao.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.NoContent, resposta.StatusCode);
        Assert.Equal(
            "http://localhost:4200",
            resposta.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var requisicaoReal = new HttpRequestMessage(HttpMethod.Get, "/health");
        requisicaoReal.Headers.Add("Origin", "http://localhost:4200");
        var respostaReal = await _cliente.SendAsync(requisicaoReal);
        Assert.Contains(
            "X-Correlation-ID",
            respostaReal.Headers.GetValues("Access-Control-Expose-Headers").Single(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Criar_ComJwtValidoRetornaProdutoCriado()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/produtos")
        {
            Content = JsonContent.Create(new
            {
                codigo = "SKU-HTTP",
                descricao = "Produto HTTP",
                saldo = 5,
            }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal("SKU-HTTP", corpo.GetProperty("codigo").GetString());
        Assert.Equal(1, corpo.GetProperty("version").GetInt64());
        Assert.NotNull(_fabrica.Repositorio.ProdutoCriado);
        Assert.NotNull(resposta.Headers.Location);
        Assert.False(resposta.Headers.Location!.IsAbsoluteUri);
    }

    [Fact]
    public async Task Criar_ComCorpoInvalidoRetornaValidationProblemDetails()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/produtos")
        {
            Content = JsonContent.Create(new { codigo = "", descricao = "", saldo = -1 }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("request.validation", corpo.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task JsonMalformado_RetornaValidationProblemDetails()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/produtos")
        {
            Content = new StringContent("{", Encoding.UTF8, "application/json"),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("request.validation", corpo.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task RotaDesconhecida_RetornaRfc7807()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/route-that-does-not-exist");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("route.not_found", corpo.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task JwtExpirado_RetornaUnauthorizedProblemDetails()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            CriarToken(expiracao: DateTime.UtcNow.AddMinutes(-1)));

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.Equal("auth.unauthorized", corpo.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task JwtComEmissorAudienciaOuAssinaturaInvalidosEhRejeitado()
    {
        var tokens = new[]
        {
            CriarToken(emissor: "wrong-issuer"),
            CriarToken(audiencia: "wrong-audience"),
            CriarToken(segredo: "different-test-secret-with-at-least-32-bytes-123456"),
            CriarTokenSemAssinatura(),
        };

        foreach (var token in tokens)
        {
            using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/api/produtos");
            requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var resposta = await _cliente.SendAsync(requisicao);

            Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
            Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task Debito_MapeiaSaldoInsuficienteParaUnprocessableEntity()
    {
        _fabrica.Repositorio.ResultadoAtualizacaoSaldo =
            Resultado<Produto>.Falha(ErrosDominio.SaldoInsuficiente);
        using var requisicao = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/produtos/{Guid.NewGuid():D}/saldo")
        {
            Content = JsonContent.Create(new { quantidade = 5, expectedVersion = 1 }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, resposta.StatusCode);
        Assert.Equal("produto.insufficient_stock", corpo.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task TempoLimiteBanco_MapeiaParaServiceUnavailableComRetryAfter()
    {
        _fabrica.Repositorio.ResultadoAtualizacaoSaldo =
            Resultado<Produto>.Falha(ErrosDominio.TempoLimiteBanco);
        using var requisicao = new HttpRequestMessage(
            HttpMethod.Patch,
            $"/api/produtos/{Guid.NewGuid():D}/saldo")
        {
            Content = JsonContent.Create(new { quantidade = 1, expectedVersion = 1 }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), resposta.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task ResolverProdutos_RejeitaJwtSemTokenDoServicoFaturamento()
    {
        using var requisicao = CriarRequisicaoResolverProdutos([Guid.NewGuid()]);

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.Forbidden, resposta.StatusCode);
        Assert.Null(_fabrica.Repositorio.UltimosIdsResolvidos);
    }

    [Fact]
    public async Task ResolverProdutos_RetornaMetadadosAutoritativosNaOrdemSolicitada()
    {
        var agora = DateTimeOffset.UtcNow;
        var primeiro = Produto.Restaurar(
            Guid.NewGuid(), "SKU-B", "Produto B", 9, 2, agora, agora, null).Valor!;
        var segundo = Produto.Restaurar(
            Guid.NewGuid(), "SKU-A", "Produto A", 3, 5, agora, agora, null).Valor!;
        _fabrica.Repositorio.ResultadoResolucao =
            Resultado<IReadOnlyList<Produto>>.Sucesso([primeiro, segundo]);
        using var requisicao = CriarRequisicaoResolverProdutos([primeiro.Id, segundo.Id]);
        requisicao.Headers.Add("X-Service-Token", EstoqueApiFactory.TokenServicoFaturamento);
        requisicao.Headers.Add("X-Correlation-ID", "resolve-products:test");

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("resolve-products:test", resposta.Headers.GetValues("X-Correlation-ID").Single());
        Assert.Equal(primeiro.Id, corpo.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal("SKU-B", corpo.GetProperty("items")[0].GetProperty("codigo").GetString());
        Assert.Equal(segundo.Id, corpo.GetProperty("items")[1].GetProperty("id").GetGuid());
        Assert.Equal([primeiro.Id, segundo.Id], _fabrica.Repositorio.UltimosIdsResolvidos);
    }

    [Fact]
    public async Task BaixaEmLote_ExigeJwtAntesDeExecutarOperacao()
    {
        using var requisicao = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/internal/estoque/baixas")
        {
            Content = JsonContent.Create(new
            {
                operacaoId = Guid.NewGuid(),
                itens = new[] { new { produtoId = Guid.NewGuid(), quantidade = 1 } },
            }),
        };
        requisicao.Headers.Add("Idempotency-Key", "nf-impressao:unauthorized");

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.Null(_fabrica.RepositorioBaixa.UltimoIdOperacao);
    }

    [Fact]
    public async Task BaixaEmLote_RejeitaJwtPublicoSemTokenDoServicoFaturamento()
    {
        using var requisicao = CriarRequisicaoBaixaEmLote(Guid.NewGuid(), Guid.NewGuid(), 1);
        requisicao.Headers.Add("Idempotency-Key", "public-client-cannot-debit");

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.Forbidden, resposta.StatusCode);
        Assert.Null(_fabrica.RepositorioBaixa.UltimoIdOperacao);
    }

    [Fact]
    public async Task BaixaEmLote_ExigeExatamenteUmaChaveIdempotencia()
    {
        using var requisicao = CriarRequisicaoBaixaEmLote(Guid.NewGuid(), Guid.NewGuid(), 1);
        requisicao.Headers.Add("X-Service-Token", EstoqueApiFactory.TokenServicoFaturamento);

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("idempotency.invalid_key", corpo.GetProperty("errorCode").GetString());
        Assert.Null(_fabrica.RepositorioBaixa.UltimoIdOperacao);
    }

    [Fact]
    public async Task BaixaEmLote_RetornaComprovanteEEncaminhaRequisicaoNormalizada()
    {
        var operacaoId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        using var requisicao = CriarRequisicaoBaixaEmLote(operacaoId, produtoId, 2);
        requisicao.Headers.Add("X-Service-Token", EstoqueApiFactory.TokenServicoFaturamento);
        requisicao.Headers.Add("Idempotency-Key", $"nf-impressao:{operacaoId:D}");

        using var clienteDireto = _fabrica.CreateClient();
        var resposta = await clienteDireto.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal(operacaoId, corpo.GetProperty("operacaoId").GetGuid());
        Assert.False(corpo.GetProperty("replayed").GetBoolean());
        Assert.Equal($"nf-impressao:{operacaoId:D}", _fabrica.RepositorioBaixa.UltimaChaveIdempotencia);
        var encaminhado = Assert.Single(_fabrica.RepositorioBaixa.UltimosItens!);
        Assert.Equal(new BaixaEstoqueItem(produtoId, 2), encaminhado);
    }

    [Fact]
    public async Task BaixaEmLote_MapeiaConflitoIdempotenciaParaRfc7807()
    {
        _fabrica.RepositorioBaixa.ResultadoRetornar =
            Resultado<BaixaEstoqueResultado>.Falha(ErrosDominio.ConflitoIdempotencia);
        using var requisicao = CriarRequisicaoBaixaEmLote(Guid.NewGuid(), Guid.NewGuid(), 1);
        requisicao.Headers.Add("X-Service-Token", EstoqueApiFactory.TokenServicoFaturamento);
        requisicao.Headers.Add("Idempotency-Key", "already-used");

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Conflict, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("idempotency.payload_conflict", corpo.GetProperty("errorCode").GetString());
        Assert.True(corpo.TryGetProperty("correlationId", out _));
    }

    private static HttpRequestMessage CriarRequisicaoBaixaEmLote(
        Guid operacaoId,
        Guid produtoId,
        int quantidade)
    {
        var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/internal/estoque/baixas")
        {
            Content = JsonContent.Create(new
            {
                operacaoId,
                itens = new[] { new { produtoId, quantidade } },
            }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        return requisicao;
    }

    private static HttpRequestMessage CriarRequisicaoResolverProdutos(IReadOnlyCollection<Guid> ids)
    {
        var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/internal/produtos/resolver")
        {
            Content = JsonContent.Create(new { produtoIds = ids }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        return requisicao;
    }

    private static string CriarToken(
        string? emissor = null,
        string? audiencia = null,
        string? segredo = null,
        DateTime? expiracao = null)
    {
        var credenciais = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(segredo ?? EstoqueApiFactory.Segredo)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            emissor ?? EstoqueApiFactory.Emissor,
            audiencia ?? EstoqueApiFactory.Audiencia,
            [new Claim("sub", "integration-test")],
            notBefore: expiracao.HasValue && expiracao.Value <= DateTime.UtcNow
                ? expiracao.Value.AddMinutes(-5)
                : DateTime.UtcNow.AddMinutes(-1),
            expires: expiracao ?? DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credenciais);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string CriarTokenSemAssinatura()
    {
        var token = new JwtSecurityToken(
            EstoqueApiFactory.Emissor,
            EstoqueApiFactory.Audiencia,
            [new Claim("sub", "integration-test")],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(5));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
