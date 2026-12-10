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
    private static readonly EstoqueServiceCredentials Credenciais =
        EstoqueServiceCredentials.Criar("test-estoque-service-token-with-32-bytes-123456");

    [Theory]
    [InlineData("development-service-token-change-me-123456")]
    [InlineData("this-is-a-dev-only-token-placeholder-123456")]
    public void CredenciaisServico_RejeitamPlaceholdersDeDesenvolvimentoEmProducao(string token)
    {
        var excecao = Assert.Throws<InvalidOperationException>(() =>
            EstoqueServiceCredentials.Criar(token, ehProducao: true));

        Assert.Contains("Production", excecao.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FalhasTransitorias_SaoRepetidasTresVezesComBackoff200400800()
    {
        var tentativas = 0;
        using var manipulador = new ManipuladorDelegado((_, _) =>
        {
            var atual = Interlocked.Increment(ref tentativas);
            return Task.FromResult(new HttpResponseMessage(
                atual < 4 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        });
        var politica = CriarPolitica();
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);
        var cronometro = Stopwatch.StartNew();

        var resultado = await cliente.BaixarAsync(
            CriarRequisicao(),
            "corr-retry",
            "Bearer token",
            CancellationToken.None);
        cronometro.Stop();

        Assert.True(resultado.EhSucesso);
        Assert.Equal(4, tentativas);
        Assert.Equal(
            [
                TimeSpan.FromMilliseconds(200),
                TimeSpan.FromMilliseconds(400),
                TimeSpan.FromMilliseconds(800),
            ],
            EstoqueResiliencePolicy.AtrasosRetentativa);
        Assert.True(
            cronometro.Elapsed >= TimeSpan.FromMilliseconds(1_300),
            $"Esperava o backoff configurado, tempo decorrido {cronometro.Elapsed}.");
    }

    [Fact]
    public async Task UnprocessableEntity_NaoEhRepetidoNemContabilizadoNoCircuitBreaker()
    {
        var tentativas = 0;
        using var manipulador = new ManipuladorDelegado((_, _) =>
        {
            Interlocked.Increment(ref tentativas);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.UnprocessableEntity));
        });
        var politica = CriarPolitica();
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);

        var resultado = await cliente.BaixarAsync(
            CriarRequisicao(),
            "corr-422",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.SaldoInsuficiente, resultado.Erro);
        Assert.Equal(1, tentativas);
        Assert.Equal(CircuitState.Closed, politica.EstadoCircuito);
    }

    [Fact]
    public async Task Requisicao_PropagaCabecalhosDeAutorizacaoCorrelacaoEIdempotencia()
    {
        RequisicaoCapturada? capturada = null;
        using var manipulador = new ManipuladorDelegado(async (mensagem, cancellationToken) =>
        {
            capturada = new RequisicaoCapturada(
                mensagem.Method,
                mensagem.RequestUri?.AbsolutePath,
                mensagem.Headers.Authorization?.ToString(),
                mensagem.Headers.GetValues(EstoqueHttpClient.NomeCabecalhoCorrelacao).Single(),
                mensagem.Headers.GetValues(EstoqueHttpClient.NomeCabecalhoIdempotencia).Single(),
                mensagem.Headers.GetValues(EstoqueServiceCredentials.NomeCabecalho).Single(),
                await mensagem.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var politica = CriarPolitica();
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);
        var notaId = Guid.NewGuid();
        var produtoId = Guid.NewGuid();
        var requisicao = new BaixaEstoqueRequest(
            notaId,
            $"nf-impressao:{notaId:D}",
            [new BaixaEstoqueItem(produtoId, 3)]);

        var resultado = await cliente.BaixarAsync(
            requisicao,
            "corr-propagation:123",
            "Bearer service-token",
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.NotNull(capturada);
        Assert.Equal(HttpMethod.Post, capturada.Metodo);
        Assert.Equal(EstoqueHttpClient.CaminhoBaixa, capturada.Caminho);
        Assert.Equal("Bearer service-token", capturada.Autorizacao);
        Assert.Equal("corr-propagation:123", capturada.CorrelationId);
        Assert.Equal($"nf-impressao:{notaId:D}", capturada.ChaveIdempotencia);
        Assert.Equal(Credenciais.Token, capturada.TokenServico);

        using var corpo = JsonDocument.Parse(capturada.Corpo);
        Assert.Equal(notaId, corpo.RootElement.GetProperty("operacaoId").GetGuid());
        var item = Assert.Single(corpo.RootElement.GetProperty("itens").EnumerateArray());
        Assert.Equal(produtoId, item.GetProperty("produtoId").GetGuid());
        Assert.Equal(3, item.GetProperty("quantidade").GetInt32());
    }

    [Fact]
    public async Task ResolverProdutos_UsaContratoProtegidoEmLoteEMapeiaMetadadosAutoritativos()
    {
        HttpMethod? metodo = null;
        string? caminho = null;
        string? autorizacao = null;
        string? correlationId = null;
        string? tokenServico = null;
        string? corpoRequisicao = null;
        var primeiroId = Guid.NewGuid();
        var segundoId = Guid.NewGuid();
        using var manipulador = new ManipuladorDelegado(async (mensagem, cancellationToken) =>
        {
            metodo = mensagem.Method;
            caminho = mensagem.RequestUri?.AbsolutePath;
            autorizacao = mensagem.Headers.Authorization?.ToString();
            correlationId = mensagem.Headers.GetValues(EstoqueHttpClient.NomeCabecalhoCorrelacao).Single();
            tokenServico = mensagem.Headers.GetValues(EstoqueServiceCredentials.NomeCabecalho).Single();
            corpoRequisicao = await mensagem.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    items = new[]
                    {
                        new { id = primeiroId, codigo = "SKU-1", descricao = "Produto 1" },
                        new { id = segundoId, codigo = "SKU-2", descricao = "Produto 2" },
                    },
                }),
            };
        });
        var politica = CriarPolitica();
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);

        var resultado = await cliente.ResolverProdutosAsync(
            [primeiroId, segundoId],
            "corr-resolve:123",
            "Bearer user-jwt",
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.Equal(HttpMethod.Post, metodo);
        Assert.Equal(EstoqueHttpClient.CaminhoResolverProdutos, caminho);
        Assert.Equal("Bearer user-jwt", autorizacao);
        Assert.Equal("corr-resolve:123", correlationId);
        Assert.Equal(Credenciais.Token, tokenServico);
        Assert.Equal([primeiroId, segundoId], resultado.Valor!.Select(item => item.Id));
        using var corpo = JsonDocument.Parse(corpoRequisicao!);
        Assert.Equal(primeiroId, corpo.RootElement.GetProperty("produtoIds")[0].GetGuid());
        Assert.Equal(segundoId, corpo.RootElement.GetProperty("produtoIds")[1].GetGuid());
    }

    [Fact]
    public async Task ResolverProdutos_NotFoundNaoEhRepetidoEMapeiaErroDeDominio()
    {
        var tentativas = 0;
        using var manipulador = new ManipuladorDelegado((_, _) =>
        {
            Interlocked.Increment(ref tentativas);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        var politica = CriarPolitica();
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);

        var resultado = await cliente.ResolverProdutosAsync(
            [Guid.NewGuid()],
            "corr-not-found",
            "Bearer user-jwt",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.ProdutoEstoqueNaoEncontrado, resultado.Erro);
        Assert.Equal(1, tentativas);
        Assert.Equal(CircuitState.Closed, politica.EstadoCircuito);
    }

    [Fact]
    public async Task TempoLimiteTentativa_EhRepetidoEMapeadoParaTempoLimiteEstoque()
    {
        var tentativas = 0;
        using var manipulador = new ManipuladorDelegado(async (_, cancellationToken) =>
        {
            Interlocked.Increment(ref tentativas);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var politica = CriarPolitica(new EstoqueResilienceSettings(
            [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            TimeSpan.FromMilliseconds(25),
            TimeSpan.FromSeconds(5),
            EstoqueResiliencePolicy.FalhasParaAbrirCircuito));
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);

        var resultado = await cliente.BaixarAsync(
            CriarRequisicao(),
            "corr-timeout",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.TempoLimiteEstoque, resultado.Erro);
        Assert.Equal(4, tentativas);
    }

    [Fact]
    public async Task CircuitBreaker_AbreAposTresOperacoesEsgotadasPorTrintaSegundos()
    {
        var tentativas = 0;
        using var manipulador = new ManipuladorDelegado((_, _) =>
        {
            Interlocked.Increment(ref tentativas);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        var configuracoes = new EstoqueResilienceSettings(
            [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            TimeSpan.FromSeconds(1),
            EstoqueResiliencePolicy.DuracaoAberturaCircuito,
            EstoqueResiliencePolicy.FalhasParaAbrirCircuito);
        var politica = CriarPolitica(configuracoes);
        using var httpClient = CriarHttpClient(manipulador);
        var cliente = new EstoqueHttpClient(httpClient, politica, Credenciais);

        for (var operacao = 0; operacao < EstoqueResiliencePolicy.FalhasParaAbrirCircuito; operacao++)
        {
            var falha = await cliente.BaixarAsync(
                CriarRequisicao(),
                $"corr-circuit-{operacao}",
                "Bearer token",
                CancellationToken.None);
            Assert.Equal(ErrosDominio.EstoqueIndisponivel, falha.Erro);
        }

        Assert.Equal(CircuitState.Open, politica.EstadoCircuito);
        Assert.Equal(12, tentativas);

        var curtoCircuitado = await cliente.BaixarAsync(
            CriarRequisicao(),
            "corr-circuit-open",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(ErrosDominio.EstoqueIndisponivel, curtoCircuitado.Erro);
        Assert.Equal(12, tentativas);
        Assert.Equal(TimeSpan.FromSeconds(30), configuracoes.DuracaoAberturaCircuito);
    }

    private static EstoqueResiliencePolicy CriarPolitica(
        EstoqueResilienceSettings? configuracoes = null) => new(
            NullLogger<EstoqueResiliencePolicy>.Instance,
            configuracoes ?? EstoqueResilienceSettings.Padrao);

    private static HttpClient CriarHttpClient(HttpMessageHandler manipulador) => new(manipulador)
    {
        BaseAddress = new Uri("http://estoque.test"),
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private static BaixaEstoqueRequest CriarRequisicao()
    {
        var notaId = Guid.NewGuid();
        return new BaixaEstoqueRequest(
            notaId,
            $"nf-impressao:{notaId:D}",
            [new BaixaEstoqueItem(Guid.NewGuid(), 1)]);
    }

    private sealed class ManipuladorDelegado(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> enviarAsync)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => enviarAsync(request, cancellationToken);
    }

    private sealed record RequisicaoCapturada(
        HttpMethod Metodo,
        string? Caminho,
        string? Autorizacao,
        string CorrelationId,
        string ChaveIdempotencia,
        string TokenServico,
        string Corpo);
}
