using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Faturamento.Api.Configuration;
using Faturamento.Application.DTOs;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Microsoft.IdentityModel.Tokens;

namespace Faturamento.Api.Tests;

public sealed class ApiContractTests : IClassFixture<FaturamentoApiFactory>
{
    private readonly FaturamentoApiFactory _factory;
    private readonly HttpClient _cliente;

    public ApiContractTests(FaturamentoApiFactory factory)
    {
        _factory = factory;
        factory.ReiniciarFakes();
        _cliente = factory.CreateClient();
        _cliente.DefaultRequestHeaders.Add(
            GatewayAuthSettings.NomeCabecalho,
            FaturamentoApiFactory.TokenServicoGateway);
    }

    [Fact]
    public async Task Health_EhAnonimoEIndependenteDeDependencias()
    {
        _factory.SondaBanco.EstaPronto = false;
        _factory.SondaRedis.EstaPronto = false;

        using var clienteDireto = _factory.CreateClient();
        var resposta = await clienteDireto.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("no-store", resposta.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Metrics_ExigeTokenGatewayEEhCompativelComPrometheus()
    {
        var resposta = await _cliente.GetAsync("/metrics");
        var corpo = await resposta.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains("target_info", corpo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metrics_RejeitaRequisicoesSemTokenGateway()
    {
        using var clienteDireto = _factory.CreateClient();

        var resposta = await clienteDireto.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
    }

    [Fact]
    public async Task Ready_DegradaGraciosamenteQuandoRedisOpcionalEstaIndisponivel()
    {
        _factory.SondaRedis.EstaPronto = false;

        var resposta = await _cliente.GetAsync("/ready");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("degraded", corpo.GetProperty("status").GetString());
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("degraded", corpo.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task Ready_DegradaGraciosamenteQuandoRabbitMqEstaIndisponivel()
    {
        _factory.SondaRabbitMq.EstaPronto = false;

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
    public async Task ImpressaoAssincrona_RetornaAcceptedERespeitaIdempotencia()
    {
        var notaId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, $"/api/notas/{notaId:D}/imprimir-async");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        requisicao.Headers.Add("Idempotency-Key", "async-print-123");

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Accepted, resposta.StatusCode);
        Assert.Equal($"/api/notas/{notaId:D}", resposta.Headers.Location?.ToString());
        Assert.Equal("PROCESSANDO", corpo.GetProperty("status").GetString());
        Assert.False(resposta.Headers.Contains("Idempotency-Replayed"));

        _factory.CasoUsoImpressaoAsync.Resultado = CasoUsoImpressaoAsyncFake.Aceito(reexecutado: true);
        using var replayReq = new HttpRequestMessage(HttpMethod.Post, $"/api/notas/{notaId:D}/imprimir-async");
        replayReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        replayReq.Headers.Add("Idempotency-Key", "async-print-123");

        var replayResp = await _cliente.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.Accepted, replayResp.StatusCode);
        Assert.Equal("true", replayResp.Headers.GetValues("Idempotency-Replayed").Single());

        using var semChave = new HttpRequestMessage(HttpMethod.Post, $"/api/notas/{notaId:D}/imprimir-async");
        semChave.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        var erroChave = await _cliente.SendAsync(semChave);
        Assert.Equal(HttpStatusCode.BadRequest, erroChave.StatusCode);

        _factory.CasoUsoImpressaoAsync.Resultado =
            Resultado<ImprimirNotaAsyncResultado>.Falha(ErrosDominio.ConflitoIdempotencia);
        using var conflitoReq = new HttpRequestMessage(HttpMethod.Post, $"/api/notas/{notaId:D}/imprimir-async");
        conflitoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        conflitoReq.Headers.Add("Idempotency-Key", "async-print-123");
        var conflitoResp = await _cliente.SendAsync(conflitoReq);
        Assert.Equal(HttpStatusCode.Conflict, conflitoResp.StatusCode);
    }

    [Fact]
    public async Task Ready_RetornaServiceUnavailableQuandoBancoEstaIndisponivel()
    {
        _factory.SondaBanco.EstaPronto = false;

        var resposta = await _cliente.GetAsync("/ready");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("service.not_ready", corpo.GetProperty("errorCode").GetString());
        Assert.Equal(TimeSpan.FromSeconds(5), resposta.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task ValidacaoAuth_ExigeJwtERetornaNoContentParaJwtValido()
    {
        using var clienteDireto = _factory.CreateClient();
        var naoAutorizado = await clienteDireto.GetAsync("/api/internal/auth/validate");
        Assert.Equal(HttpStatusCode.Unauthorized, naoAutorizado.StatusCode);

        using var requisicao = new HttpRequestMessage(HttpMethod.Get, "/api/internal/auth/validate");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        var autorizado = await clienteDireto.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.NoContent, autorizado.StatusCode);
    }

    [Fact]
    public async Task Ready_RetornaOkApenasQuandoAmbasDependenciasEstaoProntas()
    {
        using var clienteDireto = _factory.CreateClient();
        var resposta = await clienteDireto.GetAsync("/ready");
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("ok", corpo.GetProperty("checks").GetProperty("redis").GetString());
    }

    [Fact]
    public async Task Impressao_RetornaRfc7807QuandoTokenAusente()
    {
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: false, adicionarChave: true);

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("auth.unauthorized", corpo.GetProperty("errorCode").GetString());
        Assert.True(resposta.Headers.Contains("X-Correlation-ID"));
        Assert.Equal(0, _factory.CasoUsoImpressao.ContagemChamadas);
    }

    [Fact]
    public async Task RotaNegocio_RejeitaJwtDiretoSemTokenGatewayValido()
    {
        using var clienteDireto = _factory.CreateClient();
        using var semCabecalho = new HttpRequestMessage(HttpMethod.Get, "/api/notas");
        semCabecalho.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CriarToken());

        var respostaSemCabecalho = await clienteDireto.SendAsync(semCabecalho);

        Assert.Equal(HttpStatusCode.Forbidden, respostaSemCabecalho.StatusCode);
        Assert.Equal(
            "application/problem+json",
            respostaSemCabecalho.Content.Headers.ContentType?.MediaType);

        using var cabecalhoInvalido = new HttpRequestMessage(HttpMethod.Get, "/api/notas");
        cabecalhoInvalido.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", CriarToken());
        cabecalhoInvalido.Headers.Add(GatewayAuthSettings.NomeCabecalho, new string('x', 48));

        var respostaInvalida = await clienteDireto.SendAsync(cabecalhoInvalido);

        Assert.Equal(HttpStatusCode.Forbidden, respostaInvalida.StatusCode);
    }

    [Fact]
    public void GatewaySettings_RejeitaTokensCurtosEPlaceholdersEmProducao()
    {
        Assert.Throws<InvalidOperationException>(() =>
            GatewayAuthSettings.Criar("too-short", ehProducao: false));
        Assert.Throws<InvalidOperationException>(() =>
            GatewayAuthSettings.Criar(
                "production-change-me-gateway-token-123456",
                ehProducao: true));
    }

    [Fact]
    public async Task CriarNota_RetornaContratoCreated()
    {
        var produtoId = Guid.NewGuid();
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/notas")
        {
            Content = JsonContent.Create(new
            {
                itens = new[]
                {
                    new
                    {
                        produtoId,
                        quantidade = 2,
                    },
                },
            }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal("ABERTA", corpo.GetProperty("status").GetString());
        Assert.Equal(101, corpo.GetProperty("numero").GetInt64());
        Assert.Equal(produtoId, corpo.GetProperty("itens")[0].GetProperty("produtoId").GetGuid());
        Assert.Equal("SKU-AUTH-1", corpo.GetProperty("itens")[0].GetProperty("produtoCodigo").GetString());
        Assert.Equal(
            "Produto autoritativo 1",
            corpo.GetProperty("itens")[0].GetProperty("produtoDescricao").GetString());
        Assert.Equal([produtoId], _factory.EstoqueClient.UltimosIdsResolvidos);
        Assert.Equal(
            $"Bearer {requisicao.Headers.Authorization!.Parameter}",
            _factory.EstoqueClient.UltimaAutorizacao);
        Assert.StartsWith("/api/notas/", resposta.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task CriarNota_RejeitaProdutosDuplicados()
    {
        var produtoId = Guid.NewGuid();
        var itemDuplicado = new
        {
            produtoId,
            quantidade = 1,
        };
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/notas")
        {
            Content = JsonContent.Create(new { itens = new[] { itemDuplicado, itemDuplicado } }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("nota.duplicate_product", corpo.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.EstoqueClient.ChamadasResolver);
    }

    [Fact]
    public async Task CriarNota_NaoPersisteQuandoEstoqueRejeitaProduto()
    {
        _factory.EstoqueClient.ResultadoRetorno =
            Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.ProdutoEstoqueNaoEncontrado);
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/notas")
        {
            Content = JsonContent.Create(new
            {
                itens = new[] { new { produtoId = Guid.NewGuid(), quantidade = 1 } },
            }),
        };
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        requisicao.Headers.Add("X-Correlation-ID", "create-stock-failure:123");

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, resposta.StatusCode);
        Assert.Equal("estoque.product_not_found", corpo.GetProperty("errorCode").GetString());
        Assert.Null(_factory.RepositorioNota.UltimosItens);
        Assert.Equal("create-stock-failure:123", _factory.EstoqueClient.UltimoCorrelationId);
        Assert.Equal(
            $"Bearer {requisicao.Headers.Authorization!.Parameter}",
            _factory.EstoqueClient.UltimaAutorizacao);
    }

    [Fact]
    public async Task ListarNotas_DecodificaCursorKeysetERetornaProximoCursor()
    {
        var notas = Enumerable.Range(0, 3)
            .Select(indice => RepositorioNotaFake.CriarNota(numero: 30 - indice).Valor!)
            .ToArray();
        _factory.RepositorioNota.ResultadoListagem =
            Resultado<IReadOnlyList<NotaFiscal>>.Sucesso(notas);

        using var requisicao = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/notas?limit=2&cursor={Uri.EscapeDataString(NotaCursorCodec.Codificar(50))}");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal(2, corpo.GetProperty("items").GetArrayLength());
        Assert.True(corpo.GetProperty("hasMore").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(corpo.GetProperty("nextCursor").GetString()));
        Assert.Equal(50, _factory.RepositorioNota.UltimoAntesDoNumero);
        Assert.Equal(3, _factory.RepositorioNota.UltimaQuantidade);
    }

    [Fact]
    public async Task ObterNota_RetornaNotFoundComoRfc7807()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Get, $"/api/notas/{Guid.NewGuid():D}");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, resposta.StatusCode);
        Assert.Equal("nota.not_found", corpo.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task AtualizarNota_MapeiaNotaFechadaParaConflict()
    {
        _factory.RepositorioNota.ResultadoMutacao =
            Resultado<NotaFiscal>.Falha(ErrosDominio.NotaFechadaImutavel);
        using var requisicao = new HttpRequestMessage(HttpMethod.Put, $"/api/notas/{Guid.NewGuid():D}")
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
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.Conflict, resposta.StatusCode);
    }

    [Fact]
    public async Task ExcluirNota_RetornaNoContent()
    {
        using var requisicao = new HttpRequestMessage(HttpMethod.Delete, $"/api/notas/{Guid.NewGuid():D}");
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.NoContent, resposta.StatusCode);
    }

    [Fact]
    public async Task Impressao_RejeitaJwtExpiradoOuAssinadoInvalidamente()
    {
        var tokens = new[]
        {
            CriarToken(expiracao: DateTime.UtcNow.AddMinutes(-1)),
            CriarToken(segredo: "different-test-secret-with-at-least-32-bytes-123456"),
            CriarToken(emissor: "another-issuer"),
            CriarToken(audiencia: "another-audience"),
        };

        foreach (var token in tokens)
        {
            using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: false, adicionarChave: true);
            requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var resposta = await _cliente.SendAsync(requisicao);

            Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
            Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        }

        Assert.Equal(0, _factory.CasoUsoImpressao.ContagemChamadas);
    }

    [Fact]
    public async Task Impressao_ExigeChaveIdempotencia()
    {
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: false);

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("idempotency.key_required", corpo.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.CasoUsoImpressao.ContagemChamadas);
    }

    [Theory]
    [InlineData("", "idempotency.key_required")]
    [InlineData("   ", "idempotency.invalid_key")]
    public async Task Impressao_RejeitaChaveIdempotenciaEmBranco(string chave, string codigoErroEsperado)
    {
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: false);
        requisicao.Headers.TryAddWithoutValidation("Idempotency-Key", chave);

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal(codigoErroEsperado, corpo.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.CasoUsoImpressao.ContagemChamadas);
    }

    [Fact]
    public async Task Impressao_RejeitaMultiplasChavesIdempotencia()
    {
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: false);
        requisicao.Headers.TryAddWithoutValidation("Idempotency-Key", ["first", "second"]);

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("idempotency.invalid_key", corpo.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.CasoUsoImpressao.ContagemChamadas);
    }

    [Fact]
    public async Task Impressao_RejeitaChaveIdempotenciaMuitoGrande()
    {
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: false);
        requisicao.Headers.TryAddWithoutValidation("Idempotency-Key", new string('k', 256));

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Equal("idempotency.invalid_key", corpo.GetProperty("errorCode").GetString());
        Assert.Equal(0, _factory.CasoUsoImpressao.ContagemChamadas);
    }

    [Fact]
    public async Task Impressao_MapeiaFalhaEstoqueParaServiceUnavailableAmigavel()
    {
        _factory.CasoUsoImpressao.Resultado =
            Resultado<ImprimirNotaResultado>.Falha(ErrosDominio.EstoqueIndisponivel);
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: true);

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal("application/problem+json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("estoque.unavailable", corpo.GetProperty("errorCode").GetString());
        Assert.Contains("permanece aberta", corpo.GetProperty("detail").GetString());
        Assert.Equal(TimeSpan.FromSeconds(5), resposta.Headers.RetryAfter?.Delta);
    }

    [Theory]
    [InlineData("/notas/{0}/imprimir")]
    [InlineData("/api/notas/{0}/imprimir")]
    public async Task Impressao_PropagaCorrelacaoAutorizacaoEChave(string modeloRota)
    {
        var notaId = Guid.NewGuid();
        var rota = string.Format(modeloRota, notaId.ToString("D"));
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, rota);
        var token = CriarToken();
        requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        requisicao.Headers.Add("Idempotency-Key", "print-request-123");
        requisicao.Headers.Add("X-Correlation-ID", "billing-test:123");

        var resposta = await _cliente.SendAsync(requisicao);
        var corpo = await resposta.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("FECHADA", corpo.GetProperty("status").GetString());
        Assert.Equal("billing-test:123", _factory.CasoUsoImpressao.CorrelationId);
        Assert.Equal("print-request-123", _factory.CasoUsoImpressao.ChaveIdempotencia);
        Assert.Equal($"Bearer {token}", _factory.CasoUsoImpressao.Autorizacao);
        Assert.Equal("billing-test:123", resposta.Headers.GetValues("X-Correlation-ID").Single());
    }

    [Fact]
    public async Task Impressao_ReplayEhExplicitoNoCabecalhoDeResposta()
    {
        _factory.CasoUsoImpressao.Resultado = CasoUsoImpressaoFake.Sucesso(reexecutado: true);
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: true);

        var resposta = await _cliente.SendAsync(requisicao);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("true", resposta.Headers.GetValues("Idempotency-Replayed").Single());
    }

    [Fact]
    public async Task Impressao_SubstituiCorrelationIdInseguroAntesDoCasoDeUso()
    {
        using var requisicao = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: true);
        requisicao.Headers.TryAddWithoutValidation("X-Correlation-ID", "unsafe value");

        var resposta = await _cliente.SendAsync(requisicao);
        var retornado = resposta.Headers.GetValues("X-Correlation-ID").Single();

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.NotEqual("unsafe value", retornado);
        Assert.Equal(retornado, _factory.CasoUsoImpressao.CorrelationId);
        Assert.Matches("^[A-Fa-f0-9]{32}$", retornado);
    }

    [Fact]
    public async Task Cors_PermiteCabecalhoIdempotenciaEExpoeCabecalhosDeRastreamento()
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, $"/notas/{Guid.NewGuid():D}/imprimir");
        preflight.Headers.Add("Origin", "http://localhost:4200");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add(
            "Access-Control-Request-Headers",
            "authorization,content-type,idempotency-key,x-correlation-id");

        var respostaPreflight = await _cliente.SendAsync(preflight);

        Assert.Equal(HttpStatusCode.NoContent, respostaPreflight.StatusCode);
        using var real = CriarRequisicaoImpressao(Guid.NewGuid(), adicionarToken: true, adicionarChave: true);
        real.Headers.Add("Origin", "http://localhost:4200");
        var resposta = await _cliente.SendAsync(real);
        var expostos = resposta.Headers.GetValues("Access-Control-Expose-Headers").Single();
        Assert.Contains("X-Correlation-ID", expostos, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Idempotency-Replayed", expostos, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage CriarRequisicaoImpressao(
        Guid notaId,
        bool adicionarToken,
        bool adicionarChave)
    {
        var requisicao = new HttpRequestMessage(HttpMethod.Post, $"/notas/{notaId:D}/imprimir");
        if (adicionarToken)
        {
            requisicao.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CriarToken());
        }

        if (adicionarChave)
        {
            requisicao.Headers.Add("Idempotency-Key", "print-request-123");
        }

        return requisicao;
    }

    private static string CriarToken(
        string? emissor = null,
        string? audiencia = null,
        string? segredo = null,
        DateTime? expiracao = null)
    {
        var credenciais = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(segredo ?? FaturamentoApiFactory.Segredo)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            emissor ?? FaturamentoApiFactory.Emissor,
            audiencia ?? FaturamentoApiFactory.Audiencia,
            [new Claim("sub", "integration-test")],
            notBefore: expiracao.HasValue && expiracao.Value <= DateTime.UtcNow
                ? expiracao.Value.AddMinutes(-5)
                : DateTime.UtcNow.AddMinutes(-1),
            expires: expiracao ?? DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credenciais);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
