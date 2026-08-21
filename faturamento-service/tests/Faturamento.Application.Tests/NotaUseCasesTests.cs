using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.Tests;

public sealed class NotaUseCasesTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_PersistsAuthoritativeStockSnapshotAndForwardsRequestMetadata()
    {
        var productId = Guid.NewGuid();
        var repository = new FakeNotaRepository();
        var stock = new FakeEstoqueClient
        {
            ResolveResult = Result<IReadOnlyList<ProdutoSnapshot>>.Success(
                [new ProdutoSnapshot(productId, " SKU-AUTH ", " Produto autoritativo ")]),
        };
        var useCases = CreateUseCases(repository, stock);

        var result = await useCases.CreateAsync(
            new CreateNotaCommand([new NotaItemCommand(productId, 2)]),
            "corr-create:123",
            "Bearer jwt-token",
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(repository.LastItems!);
        Assert.Equal("SKU-AUTH", item.ProdutoCodigo);
        Assert.Equal("Produto autoritativo", item.ProdutoDescricao);
        Assert.Equal("ABERTA", result.Value!.Status);
        Assert.Equal([productId], stock.LastResolvedIds);
        Assert.Equal("corr-create:123", stock.LastCorrelationId);
        Assert.Equal("Bearer jwt-token", stock.LastAuthorization);
        Assert.Equal(1, repository.CreateCalls);
    }

    [Fact]
    public async Task Create_RejectsDuplicateProductsBeforeCallingStockOrRepository()
    {
        var repository = new FakeNotaRepository();
        var stock = new FakeEstoqueClient();
        var useCases = CreateUseCases(repository, stock);
        var productId = Guid.NewGuid();

        var result = await useCases.CreateAsync(
            new CreateNotaCommand(
            [
                new NotaItemCommand(productId, 1),
                new NotaItemCommand(productId, 2),
            ]),
            "corr-duplicate",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(Errors.DuplicateItemProduct, result.Error);
        Assert.Equal(0, stock.ResolveCalls);
        Assert.Equal(0, repository.CreateCalls);
    }

    [Fact]
    public async Task Create_RejectsMoreThanMaximumItemsBeforeCallingStockOrRepository()
    {
        var repository = new FakeNotaRepository();
        var stock = new FakeEstoqueClient();
        var useCases = CreateUseCases(repository, stock);
        var items = Enumerable.Range(0, NotaUseCases.MaxItems + 1)
            .Select(_ => new NotaItemCommand(Guid.NewGuid(), 1))
            .ToArray();

        var result = await useCases.CreateAsync(
            new CreateNotaCommand(items),
            "corr-too-many-items",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(Errors.TooManyInvoiceItems, result.Error);
        Assert.Equal(0, stock.ResolveCalls);
        Assert.Equal(0, repository.CreateCalls);
    }

    [Fact]
    public async Task Create_DoesNotPersistWhenStockResolutionFails()
    {
        var repository = new FakeNotaRepository();
        var stock = new FakeEstoqueClient
        {
            ResolveResult = Result<IReadOnlyList<ProdutoSnapshot>>.Failure(
                Errors.StockUnavailable),
        };
        var useCases = CreateUseCases(repository, stock);

        var result = await useCases.CreateAsync(
            new CreateNotaCommand([new NotaItemCommand(Guid.NewGuid(), 1)]),
            "corr-stock-failure",
            "Bearer token",
            CancellationToken.None);

        Assert.Equal(Errors.StockUnavailable, result.Error);
        Assert.Equal(1, stock.ResolveCalls);
        Assert.Equal(0, repository.CreateCalls);
    }

    [Fact]
    public async Task Update_ResolvesSnapshotBeforeReplacingItems()
    {
        var invoiceId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var repository = new FakeNotaRepository();
        var stock = new FakeEstoqueClient
        {
            ResolveResult = Result<IReadOnlyList<ProdutoSnapshot>>.Success(
                [new ProdutoSnapshot(productId, "SKU-UPDATED", "Produto atualizado")]),
        };
        var useCases = CreateUseCases(repository, stock);

        var result = await useCases.UpdateAsync(
            new UpdateNotaCommand(invoiceId, [new NotaItemCommand(productId, 4)]),
            "corr-update",
            "Bearer update-token",
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(repository.LastItems!);
        Assert.Equal("SKU-UPDATED", item.ProdutoCodigo);
        Assert.Equal("Produto atualizado", item.ProdutoDescricao);
        Assert.Equal(4, item.Quantidade);
        Assert.Equal(1, repository.ReplaceCalls);
        Assert.Equal("corr-update", stock.LastCorrelationId);
        Assert.Equal("Bearer update-token", stock.LastAuthorization);
    }

    [Fact]
    public async Task List_UsesDescendingKeysetAndReturnsOpaqueNextCursor()
    {
        var repository = new FakeNotaRepository
        {
            ListResult = Result<IReadOnlyList<NotaFiscal>>.Success(
            [
                CreateInvoice(30),
                CreateInvoice(29),
                CreateInvoice(28),
            ]),
        };
        var useCases = CreateUseCases(repository, new FakeEstoqueClient());

        var result = await useCases.ListAsync(
            new ListNotasQuery(NotaCursorCodec.Encode(50), 2),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(50, repository.LastBeforeNumero);
        Assert.Equal(3, repository.LastTake);
        Assert.Equal([30L, 29L], result.Value!.Items.Select(item => item.Numero));
        Assert.True(result.Value.HasMore);
        Assert.Equal(29, NotaCursorCodec.Decode(result.Value.NextCursor).Value);
    }

    [Theory]
    [InlineData("not-base64")]
    [InlineData("eHh4")]
    public async Task List_RejectsMalformedCursor(string cursor)
    {
        var repository = new FakeNotaRepository();
        var useCases = CreateUseCases(repository, new FakeEstoqueClient());

        var result = await useCases.ListAsync(
            new ListNotasQuery(cursor, 20),
            CancellationToken.None);

        Assert.Equal(Errors.InvalidCursor, result.Error);
        Assert.Null(repository.LastTake);
    }

    private static NotaUseCases CreateUseCases(
        FakeNotaRepository repository,
        FakeEstoqueClient stock) =>
        new(repository, stock, new FixedTimeProvider(Now));

    private static NotaFiscal CreateInvoice(long number)
    {
        var id = Guid.NewGuid();
        var item = ItemNota.Restore(
            Guid.NewGuid(),
            id,
            Guid.NewGuid(),
            $"SKU-{number}",
            "Produto",
            1,
            Now).Value!;
        return NotaFiscal.Restore(
            id,
            number,
            StatusNF.Aberta,
            [item],
            Now,
            Now,
            null).Value!;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeEstoqueClient : IEstoqueClient
    {
        public int ResolveCalls { get; private set; }
        public IReadOnlyCollection<Guid>? LastResolvedIds { get; private set; }
        public string? LastCorrelationId { get; private set; }
        public string? LastAuthorization { get; private set; }
        public Result<IReadOnlyList<ProdutoSnapshot>> ResolveResult { get; init; } =
            Result<IReadOnlyList<ProdutoSnapshot>>.Success([]);

        public Task<Result<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
            IReadOnlyCollection<Guid> produtoIds,
            string correlationId,
            string? authorization,
            CancellationToken cancellationToken)
        {
            ResolveCalls++;
            LastResolvedIds = produtoIds.ToArray();
            LastCorrelationId = correlationId;
            LastAuthorization = authorization;
            return Task.FromResult(ResolveResult);
        }

        public Task<Result> BaixarAsync(
            BaixaEstoqueRequest request,
            string correlationId,
            string? authorization,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success());
    }

    private sealed class FakeNotaRepository : INotaRepository
    {
        public IReadOnlyList<ItemNota>? LastItems { get; private set; }
        public long? LastBeforeNumero { get; private set; }
        public int? LastTake { get; private set; }
        public int CreateCalls { get; private set; }
        public int ReplaceCalls { get; private set; }
        public Result<IReadOnlyList<NotaFiscal>> ListResult { get; init; } =
            Result<IReadOnlyList<NotaFiscal>>.Success([]);

        public Task<Result<NotaFiscal>> CreateAsync(
            Guid id,
            IReadOnlyList<ItemNota> itens,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            CreateCalls++;
            LastItems = itens;
            return Task.FromResult(Restore(id, itens, now));
        }

        public Task<Result<NotaFiscal>> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Result<NotaFiscal>.Failure(Errors.InvoiceNotFound));

        public Task<Result<IReadOnlyList<NotaFiscal>>> ListAsync(
            long? beforeNumero,
            int take,
            CancellationToken cancellationToken)
        {
            LastBeforeNumero = beforeNumero;
            LastTake = take;
            return Task.FromResult(ListResult);
        }

        public Task<Result<NotaFiscal>> ReplaceItemsAsync(
            Guid id,
            IReadOnlyList<ItemNota> itens,
            DateTimeOffset now,
            CancellationToken cancellationToken)
        {
            ReplaceCalls++;
            LastItems = itens;
            return Task.FromResult(Restore(id, itens, now));
        }

        public Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Failure(Errors.InvoiceNotFound));

        private static Result<NotaFiscal> Restore(
            Guid id,
            IReadOnlyList<ItemNota> itens,
            DateTimeOffset now) =>
            NotaFiscal.Restore(id, 1, StatusNF.Aberta, itens, now, now, null);
    }
}
