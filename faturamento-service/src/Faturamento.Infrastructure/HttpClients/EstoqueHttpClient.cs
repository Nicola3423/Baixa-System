using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Faturamento.Infrastructure.HttpClients;

public sealed class EstoqueHttpClient : IEstoqueClient
{
    public const string CaminhoBaixa = "/api/internal/estoque/baixas";
    public const string CaminhoResolverProdutos = "/api/internal/produtos/resolver";
    public const string NomeCabecalhoCorrelacao = "X-Correlation-ID";
    public const string NomeCabecalhoIdempotencia = "Idempotency-Key";

    private readonly HttpClient _httpClient;
    private readonly EstoqueResiliencePolicy _resiliencia;
    private readonly EstoqueServiceCredentials _credenciais;

    public EstoqueHttpClient(
        HttpClient httpClient,
        EstoqueResiliencePolicy resiliencia,
        EstoqueServiceCredentials credenciais)
    {
        _httpClient = httpClient;
        _resiliencia = resiliencia;
        _credenciais = credenciais;
    }

    public async Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        var idsSolicitados = produtoIds.ToArray();
        var contextoPolitica = new Context("estoque-produtos-resolver", new Dictionary<string, object>
        {
            ["InvoiceId"] = "catalog-lookup",
            ["CorrelationId"] = correlationId,
        });

        try
        {
            using var resposta = await _resiliencia.Pipeline.ExecuteAsync(
                (_, token) => EnviarTentativaResolucaoAsync(
                    idsSolicitados,
                    correlationId,
                    autorizacao,
                    token),
                contextoPolitica,
                cancellationToken).ConfigureAwait(false);

            if (!resposta.IsSuccessStatusCode)
            {
                return resposta.StatusCode switch
                {
                    HttpStatusCode.NotFound =>
                        Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.ProdutoEstoqueNaoEncontrado),
                    HttpStatusCode.RequestTimeout =>
                        Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.TempoLimiteEstoque),
                    _ => Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.EstoqueIndisponivel),
                };
            }

            var payload = await resposta.Content.ReadFromJsonAsync<ResolverProdutosResposta>(
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!EhResolucaoValida(payload, idsSolicitados))
            {
                return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.EstoqueIndisponivel);
            }

            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso(
                payload!.Itens
                    .Select(item => new ProdutoSnapshot(item.Id, item.Codigo, item.Descricao))
                    .ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.RequisicaoCancelada);
        }
        catch (TimeoutRejectedException)
        {
            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.TempoLimiteEstoque);
        }
        catch (BrokenCircuitException)
        {
            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.EstoqueIndisponivel);
        }
        catch (HttpRequestException)
        {
            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.EstoqueIndisponivel);
        }
        catch (JsonException)
        {
            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.EstoqueIndisponivel);
        }
        catch (Exception excecao) when (
            excecao is InvalidOperationException or IOException or NotSupportedException)
        {
            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Falha(ErrosDominio.EstoqueIndisponivel);
        }
    }

    public async Task<Resultado> BaixarAsync(
        BaixaEstoqueRequest requisicao,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        var contextoPolitica = new Context("estoque-baixa", new Dictionary<string, object>
        {
            ["InvoiceId"] = requisicao.NotaFiscalId,
            ["CorrelationId"] = correlationId,
        });

        try
        {
            using var resposta = await _resiliencia.Pipeline.ExecuteAsync(
                (_, token) => EnviarTentativaBaixaAsync(
                    requisicao,
                    correlationId,
                    autorizacao,
                    token),
                contextoPolitica,
                cancellationToken).ConfigureAwait(false);

            if (resposta.IsSuccessStatusCode)
            {
                return Resultado.Sucesso();
            }

            return resposta.StatusCode switch
            {
                HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound =>
                    Resultado.Falha(ErrosDominio.SaldoInsuficiente),
                HttpStatusCode.RequestTimeout => Resultado.Falha(ErrosDominio.TempoLimiteEstoque),
                _ => Resultado.Falha(ErrosDominio.EstoqueIndisponivel),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Resultado.Falha(ErrosDominio.RequisicaoCancelada);
        }
        catch (TimeoutRejectedException)
        {
            return Resultado.Falha(ErrosDominio.TempoLimiteEstoque);
        }
        catch (BrokenCircuitException)
        {
            return Resultado.Falha(ErrosDominio.EstoqueIndisponivel);
        }
        catch (HttpRequestException)
        {
            return Resultado.Falha(ErrosDominio.EstoqueIndisponivel);
        }
        catch (Exception excecao) when (excecao is InvalidOperationException or IOException)
        {
            return Resultado.Falha(ErrosDominio.EstoqueIndisponivel);
        }
    }

    private async Task<HttpResponseMessage> EnviarTentativaBaixaAsync(
        BaixaEstoqueRequest requisicao,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        using var mensagem = new HttpRequestMessage(HttpMethod.Post, CaminhoBaixa)
        {
            Content = JsonContent.Create(new BaixaPayload(
                requisicao.NotaFiscalId,
                requisicao.Itens.Select(item =>
                    new BaixaItemPayload(item.ProdutoId, item.Quantidade)).ToArray())),
        };
        mensagem.Headers.TryAddWithoutValidation(
            NomeCabecalhoIdempotencia,
            requisicao.ChaveIdempotencia);
        AdicionarCabecalhosEncaminhados(mensagem, correlationId, autorizacao);

        return await _httpClient.SendAsync(
            mensagem,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> EnviarTentativaResolucaoAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        using var mensagem = new HttpRequestMessage(HttpMethod.Post, CaminhoResolverProdutos)
        {
            Content = JsonContent.Create(new ResolverProdutosPayload(produtoIds)),
        };
        AdicionarCabecalhosEncaminhados(mensagem, correlationId, autorizacao);

        return await _httpClient.SendAsync(
            mensagem,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
    }

    private void AdicionarCabecalhosEncaminhados(
        HttpRequestMessage mensagem,
        string correlationId,
        string? autorizacao)
    {
        mensagem.Headers.TryAddWithoutValidation(NomeCabecalhoCorrelacao, correlationId);
        mensagem.Headers.TryAddWithoutValidation(
            EstoqueServiceCredentials.NomeCabecalho,
            _credenciais.Token);

        if (AuthenticationHeaderValue.TryParse(autorizacao, out var autenticacao))
        {
            mensagem.Headers.Authorization = autenticacao;
        }
    }

    private static bool EhResolucaoValida(
        ResolverProdutosResposta? payload,
        IReadOnlyCollection<Guid> idsSolicitados)
    {
        if (payload?.Itens is null || payload.Itens.Count != idsSolicitados.Count)
        {
            return false;
        }

        var solicitados = idsSolicitados.ToHashSet();
        var retornados = new HashSet<Guid>();
        return payload.Itens.All(item =>
            item.Id != Guid.Empty &&
            solicitados.Contains(item.Id) &&
            retornados.Add(item.Id) &&
            !string.IsNullOrWhiteSpace(item.Codigo) &&
            !string.IsNullOrWhiteSpace(item.Descricao));
    }

    private sealed record BaixaPayload(
        Guid OperacaoId,
        IReadOnlyList<BaixaItemPayload> Itens);

    private sealed record BaixaItemPayload(Guid ProdutoId, int Quantidade);

    private sealed record ResolverProdutosPayload(IReadOnlyCollection<Guid> ProdutoIds);

    private sealed record ResolverProdutosResposta(
        [property: JsonPropertyName("items")] IReadOnlyList<ProdutoResolvidoItem> Itens);

    private sealed record ProdutoResolvidoItem(Guid Id, string Codigo, string Descricao);
}
