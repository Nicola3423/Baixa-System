using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Faturamento.Infrastructure.HttpClients;

public sealed class EstoqueHttpClient : IEstoqueClient
{
    public const string DebitPath = "/api/internal/estoque/baixas";
    public const string ResolveProductsPath = "/api/internal/produtos/resolver";
    public const string CorrelationHeaderName = "X-Correlation-ID";
    public const string IdempotencyHeaderName = "Idempotency-Key";

    private readonly HttpClient _httpClient;
    private readonly EstoqueResiliencePolicy _resilience;
    private readonly EstoqueServiceCredentials _credentials;

    public EstoqueHttpClient(
        HttpClient httpClient,
        EstoqueResiliencePolicy resilience,
        EstoqueServiceCredentials credentials)
    {
        _httpClient = httpClient;
        _resilience = resilience;
        _credentials = credentials;
    }

    public async Task<Result<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        var requestedIds = produtoIds.ToArray();
        var policyContext = new Context("estoque-produtos-resolver", new Dictionary<string, object>
        {
            ["InvoiceId"] = "catalog-lookup",
            ["CorrelationId"] = correlationId,
        });

        try
        {
            using var response = await _resilience.Pipeline.ExecuteAsync(
                (_, token) => SendResolveAttemptAsync(
                    requestedIds,
                    correlationId,
                    authorization,
                    token),
                policyContext,
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return response.StatusCode switch
                {
                    HttpStatusCode.NotFound =>
                        Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockProductNotFound),
                    HttpStatusCode.RequestTimeout =>
                        Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockTimeout),
                    _ => Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockUnavailable),
                };
            }

            var payload = await response.Content.ReadFromJsonAsync<ResolveProductsResponse>(
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!IsValidResolution(payload, requestedIds))
            {
                return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockUnavailable);
            }

            return Result<IReadOnlyList<ProdutoSnapshot>>.Success(
                payload!.Items
                    .Select(item => new ProdutoSnapshot(item.Id, item.Codigo, item.Descricao))
                    .ToArray());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.RequestCancelled);
        }
        catch (TimeoutRejectedException)
        {
            return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockTimeout);
        }
        catch (BrokenCircuitException)
        {
            return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockUnavailable);
        }
        catch (HttpRequestException)
        {
            return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockUnavailable);
        }
        catch (JsonException)
        {
            return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockUnavailable);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or IOException or NotSupportedException)
        {
            return Result<IReadOnlyList<ProdutoSnapshot>>.Failure(Errors.StockUnavailable);
        }
    }

    public async Task<Result> BaixarAsync(
        BaixaEstoqueRequest request,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        var policyContext = new Context("estoque-baixa", new Dictionary<string, object>
        {
            ["InvoiceId"] = request.NotaFiscalId,
            ["CorrelationId"] = correlationId,
        });

        try
        {
            using var response = await _resilience.Pipeline.ExecuteAsync(
                (_, token) => SendAttemptAsync(
                    request,
                    correlationId,
                    authorization,
                    token),
                policyContext,
                cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return Result.Success();
            }

            return response.StatusCode switch
            {
                HttpStatusCode.UnprocessableEntity or HttpStatusCode.NotFound =>
                    Result.Failure(Errors.InsufficientStock),
                HttpStatusCode.RequestTimeout => Result.Failure(Errors.StockTimeout),
                _ => Result.Failure(Errors.StockUnavailable),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result.Failure(Errors.RequestCancelled);
        }
        catch (TimeoutRejectedException)
        {
            return Result.Failure(Errors.StockTimeout);
        }
        catch (BrokenCircuitException)
        {
            return Result.Failure(Errors.StockUnavailable);
        }
        catch (HttpRequestException)
        {
            return Result.Failure(Errors.StockUnavailable);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            return Result.Failure(Errors.StockUnavailable);
        }
    }

    private async Task<HttpResponseMessage> SendAttemptAsync(
        BaixaEstoqueRequest request,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, DebitPath)
        {
            Content = JsonContent.Create(new DebitRequest(
                request.NotaFiscalId,
                request.Itens.Select(item =>
                    new DebitItemRequest(item.ProdutoId, item.Quantidade)).ToArray())),
        };
        message.Headers.TryAddWithoutValidation(
            IdempotencyHeaderName,
            request.IdempotencyKey);
        message.Headers.TryAddWithoutValidation(
            CorrelationHeaderName,
            correlationId);
        message.Headers.TryAddWithoutValidation(
            EstoqueServiceCredentials.HeaderName,
            _credentials.Token);

        if (AuthenticationHeaderValue.TryParse(authorization, out var authentication))
        {
            message.Headers.Authorization = authentication;
        }

        return await _httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendResolveAttemptAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, ResolveProductsPath)
        {
            Content = JsonContent.Create(new ResolveProductsRequest(produtoIds)),
        };
        AddForwardedHeaders(message, correlationId, authorization);

        return await _httpClient.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
    }

    private void AddForwardedHeaders(
        HttpRequestMessage message,
        string correlationId,
        string? authorization)
    {
        message.Headers.TryAddWithoutValidation(CorrelationHeaderName, correlationId);
        message.Headers.TryAddWithoutValidation(
            EstoqueServiceCredentials.HeaderName,
            _credentials.Token);

        if (AuthenticationHeaderValue.TryParse(authorization, out var authentication))
        {
            message.Headers.Authorization = authentication;
        }
    }

    private static bool IsValidResolution(
        ResolveProductsResponse? payload,
        IReadOnlyCollection<Guid> requestedIds)
    {
        if (payload?.Items is null || payload.Items.Count != requestedIds.Count)
        {
            return false;
        }

        var requested = requestedIds.ToHashSet();
        var returned = new HashSet<Guid>();
        return payload.Items.All(item =>
            item.Id != Guid.Empty &&
            requested.Contains(item.Id) &&
            returned.Add(item.Id) &&
            !string.IsNullOrWhiteSpace(item.Codigo) &&
            !string.IsNullOrWhiteSpace(item.Descricao));
    }

    private sealed record DebitRequest(
        Guid OperacaoId,
        IReadOnlyList<DebitItemRequest> Itens);

    private sealed record DebitItemRequest(Guid ProdutoId, int Quantidade);

    private sealed record ResolveProductsRequest(IReadOnlyCollection<Guid> ProdutoIds);

    private sealed record ResolveProductsResponse(IReadOnlyList<ResolveProductItem> Items);

    private sealed record ResolveProductItem(Guid Id, string Codigo, string Descricao);
}
