using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.Tests;

public sealed class ImprimirNotaUseCaseTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Execute_RejectsMissingKeyBeforeClaim()
    {
        var repository = new FakeRepository();
        var stock = new FakeEstoqueClient();
        var useCase = new ImprimirNotaUseCase(repository, stock);

        var result = await useCase.ExecuteAsync(
            Guid.NewGuid(),
            " ",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.RequiredIdempotencyKey, result.Error);
        Assert.Equal(0, repository.ClaimCalls);
        Assert.Equal(0, stock.Calls);
    }

    [Fact]
    public async Task Execute_ReplaysCompletedClaimWithoutCallingStock()
    {
        var closed = Invoice(StatusNF.Fechada);
        var repository = new FakeRepository
        {
            ClaimResult = Result<ImpressaoClaim>.Success(
                new ImpressaoClaim(closed, Replayed: true)),
        };
        var stock = new FakeEstoqueClient();
        var useCase = new ImprimirNotaUseCase(repository, stock);

        var result = await useCase.ExecuteAsync(
            closed.Id,
            "key-1",
            "corr-1",
            "Bearer token",
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.Replayed);
        Assert.Equal(StatusNF.Fechada, result.Value.Status);
        Assert.Equal(0, stock.Calls);
        Assert.Equal(0, repository.CompleteCalls);
    }

    [Fact]
    public async Task Execute_AggregatesProductsAndPropagatesCallContext()
    {
        var productId = Guid.NewGuid();
        var open = Invoice(StatusNF.Aberta, productId, 2, 3);
        var closed = Close(open);
        var repository = new FakeRepository
        {
            ClaimResult = Result<ImpressaoClaim>.Success(
                new ImpressaoClaim(open, Replayed: false)),
            CompleteResult = Result<NotaFiscal>.Success(closed),
        };
        var stock = new FakeEstoqueClient();
        var useCase = new ImprimirNotaUseCase(repository, stock);

        var result = await useCase.ExecuteAsync(
            open.Id,
            " key-1 ",
            "corr-123",
            "Bearer service-token",
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.Replayed);
        Assert.Equal(StatusNF.Fechada, result.Value.Status);
        Assert.Equal(1, stock.Calls);
        Assert.Equal("corr-123", stock.LastCorrelationId);
        Assert.Equal("Bearer service-token", stock.LastAuthorization);
        Assert.Equal(
            ImprimirNotaUseCase.CreateDownstreamIdempotencyKey(open.Id),
            stock.LastRequest!.IdempotencyKey);
        var item = Assert.Single(stock.LastRequest.Itens);
        Assert.Equal(productId, item.ProdutoId);
        Assert.Equal(5, item.Quantidade);
        Assert.Equal("key-1", repository.LastKey);
        Assert.Equal(64, repository.LastHash!.Length);
        Assert.Equal(1, repository.CompleteCalls);
        Assert.Equal(0, repository.FailCalls);
    }

    public static TheoryData<Error> AmbiguousStockErrors => new()
    {
        Errors.StockTimeout,
        Errors.StockUnavailable,
        Errors.RequestCancelled,
    };

    public static TheoryData<Error> ConfirmedStockErrors => new()
    {
        Errors.InsufficientStock,
        Errors.InvalidItemQuantity,
    };

    [Theory]
    [MemberData(nameof(AmbiguousStockErrors))]
    public async Task Execute_MakesClaimRetryableWhenStockOutcomeIsAmbiguous(Error stockError)
    {
        var open = Invoice(StatusNF.Aberta);
        var repository = new FakeRepository
        {
            ClaimResult = Result<ImpressaoClaim>.Success(
                new ImpressaoClaim(open, Replayed: false)),
        };
        var stock = new FakeEstoqueClient
        {
            Result = Result.Failure(stockError),
        };
        var useCase = new ImprimirNotaUseCase(repository, stock);

        var result = await useCase.ExecuteAsync(
            open.Id,
            "key-1",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(stockError, result.Error);
        Assert.Equal(1, repository.MakeRetryableCalls);
        Assert.Equal(0, repository.FailCalls);
        Assert.Equal(0, repository.CompleteCalls);
    }

    [Theory]
    [MemberData(nameof(ConfirmedStockErrors))]
    public async Task Execute_MarksClaimFailedWhenStockRejectionIsConfirmed(Error stockError)
    {
        var open = Invoice(StatusNF.Aberta);
        var repository = new FakeRepository
        {
            ClaimResult = Result<ImpressaoClaim>.Success(
                new ImpressaoClaim(open, Replayed: false)),
        };
        var stock = new FakeEstoqueClient
        {
            Result = Result.Failure(stockError),
        };
        var useCase = new ImprimirNotaUseCase(repository, stock);

        var result = await useCase.ExecuteAsync(
            open.Id,
            "key-1",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(stockError, result.Error);
        Assert.Equal(1, repository.FailCalls);
        Assert.Equal(stockError, repository.LastFailureReason);
        Assert.Equal(0, repository.MakeRetryableCalls);
        Assert.Equal(0, repository.CompleteCalls);
    }

    [Fact]
    public async Task Execute_DoesNotCallDependencyWhenClaimFails()
    {
        var repository = new FakeRepository
        {
            ClaimResult = Result<ImpressaoClaim>.Failure(Errors.IdempotencyInProgress),
        };
        var stock = new FakeEstoqueClient();
        var useCase = new ImprimirNotaUseCase(repository, stock);

        var result = await useCase.ExecuteAsync(
            Guid.NewGuid(),
            "key-1",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.IdempotencyInProgress, result.Error);
        Assert.Equal(0, stock.Calls);
    }

    private static NotaFiscal Invoice(
        StatusNF status,
        Guid? productId = null,
        params int[] quantities)
    {
        var invoiceId = Guid.NewGuid();
        var values = quantities.Length == 0 ? [2] : quantities;
        var items = values.Select(quantity => ItemNota.Restore(
            Guid.NewGuid(),
            invoiceId,
            productId ?? Guid.NewGuid(),
            "SKU",
            "Produto",
            quantity,
            Now).Value!).ToArray();
        return NotaFiscal.Restore(
            invoiceId,
            10,
            status,
            items,
            Now,
            Now,
            status == StatusNF.Fechada ? Now : null).Value!;
    }

    private static NotaFiscal Close(NotaFiscal invoice) =>
        invoice.Fechar(Now.AddSeconds(1)).Value!;

    private sealed class FakeEstoqueClient : IEstoqueClient
    {
        public int Calls { get; private set; }
        public BaixaEstoqueRequest? LastRequest { get; private set; }
        public string? LastCorrelationId { get; private set; }
        public string? LastAuthorization { get; private set; }
        public Result Result { get; init; } = Faturamento.Domain.Common.Result.Success();

        public Task<Result<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
            IReadOnlyCollection<Guid> produtoIds,
            string correlationId,
            string? authorization,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result<IReadOnlyList<ProdutoSnapshot>>.Success([]));

        public Task<Result> BaixarAsync(
            BaixaEstoqueRequest request,
            string correlationId,
            string? authorization,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequest = request;
            LastCorrelationId = correlationId;
            LastAuthorization = authorization;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeRepository : IImpressaoRepository
    {
        public int ClaimCalls { get; private set; }
        public int CompleteCalls { get; private set; }
        public int FailCalls { get; private set; }
        public int MakeRetryableCalls { get; private set; }
        public string? LastKey { get; private set; }
        public string? LastHash { get; private set; }
        public Error? LastFailureReason { get; private set; }
        public Result<ImpressaoClaim> ClaimResult { get; init; } =
            Result<ImpressaoClaim>.Failure(Errors.InvoiceNotFound);
        public Result<NotaFiscal> CompleteResult { get; init; } =
            Result<NotaFiscal>.Failure(Errors.InvoiceNotFound);

        public Task<Result<ImpressaoClaim>> TryClaimAsync(
            Guid notaFiscalId,
            string scope,
            string idempotencyKey,
            string requestHash,
            CancellationToken cancellationToken)
        {
            ClaimCalls++;
            LastKey = idempotencyKey;
            LastHash = requestHash;
            return Task.FromResult(ClaimResult);
        }

        public Task<Result<NotaFiscal>> CompleteAsync(
            Guid notaFiscalId,
            string scope,
            string idempotencyKey,
            string requestHash,
            CancellationToken cancellationToken)
        {
            CompleteCalls++;
            return Task.FromResult(CompleteResult);
        }

        public Task<Result> FailAsync(
            Guid notaFiscalId,
            string scope,
            string idempotencyKey,
            string requestHash,
            Error reason,
            CancellationToken cancellationToken)
        {
            FailCalls++;
            LastFailureReason = reason;
            return Task.FromResult(Faturamento.Domain.Common.Result.Success());
        }

        public Task<Result> MakeClaimRetryableAsync(
            Guid notaFiscalId,
            string scope,
            string idempotencyKey,
            string requestHash,
            CancellationToken cancellationToken)
        {
            MakeRetryableCalls++;
            return Task.FromResult(Faturamento.Domain.Common.Result.Success());
        }
    }
}
