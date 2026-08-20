using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;

namespace Estoque.Application.Tests;

public sealed class ProdutoUseCasesTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_DoesNotCallRepositoryWhenInputIsInvalid()
    {
        var repository = new FakeProdutoRepository();
        var useCases = CreateUseCases(repository);

        var result = await useCases.CreateAsync(
            new CreateProdutoCommand("", "Produto", 0),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidProductCode, result.Error);
        Assert.Equal(0, repository.CreateCalls);
    }

    [Fact]
    public async Task UpdateSaldo_ForwardsExpectedVersionAndQuantity()
    {
        var product = Product("SKU", saldo: 7, version: 4);
        var repository = new FakeProdutoRepository
        {
            UpdateSaldoResult = Result<Produto>.Success(product),
        };
        var useCases = CreateUseCases(repository);

        var result = await useCases.UpdateSaldoAsync(
            new UpdateSaldoCommand(product.Id, 3, 4),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal((product.Id, 4L, 3), repository.LastStockUpdate);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    public async Task UpdateSaldo_RejectsInvalidQuantityOrVersion(int quantity, long version)
    {
        var repository = new FakeProdutoRepository();
        var useCases = CreateUseCases(repository);

        var result = await useCases.UpdateSaldoAsync(
            new UpdateSaldoCommand(Guid.NewGuid(), quantity, version),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Null(repository.LastStockUpdate);
    }

    [Fact]
    public async Task List_UsesOpaqueCursorAndReturnsNextPageToken()
    {
        var first = Product("A", 1, 1);
        var second = Product("B", 1, 1);
        var extra = Product("C", 1, 1);
        var repository = new FakeProdutoRepository
        {
            Products = [first, second, extra],
        };
        var useCases = CreateUseCases(repository);

        var result = await useCases.ListAsync(
            new ListProdutosQuery(null, 2),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value!.Items.Count);
        Assert.True(result.Value.HasMore);
        Assert.False(string.IsNullOrWhiteSpace(result.Value.NextCursor));

        var decoded = CursorCodec.Decode(result.Value.NextCursor);
        Assert.True(decoded.IsSuccess);
        Assert.Equal("B", decoded.Value!.Value);
        Assert.Equal(3, repository.LastTake);
    }

    [Fact]
    public async Task List_RejectsTamperedCursorBeforeRepositoryCall()
    {
        var repository = new FakeProdutoRepository();
        var useCases = CreateUseCases(repository);

        var result = await useCases.ListAsync(
            new ListProdutosQuery("not-a-valid-cursor", 20),
            CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidCursor, result.Error);
        Assert.Equal(0, repository.ListCalls);
    }

    [Fact]
    public async Task ResolveActive_PreservesRequestedOrderAndReturnsOnlyMetadata()
    {
        var first = Product("SKU-B", 7, 3);
        var second = Product("SKU-A", 2, 8);
        var repository = new FakeProdutoRepository
        {
            ResolveResult = Result<IReadOnlyList<Produto>>.Success([first, second]),
        };
        var useCases = CreateUseCases(repository);

        var result = await useCases.ResolveActiveAsync(
            new ResolveProdutosCommand([first.Id, second.Id]),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal([first.Id, second.Id], result.Value!.Items.Select(item => item.Id));
        Assert.Equal(["SKU-B", "SKU-A"], result.Value.Items.Select(item => item.Codigo));
        Assert.Equal([first.Id, second.Id], repository.LastResolvedIds);
    }

    [Fact]
    public async Task ResolveActive_RejectsDuplicateIdsBeforeRepositoryCall()
    {
        var repository = new FakeProdutoRepository();
        var useCases = CreateUseCases(repository);
        var id = Guid.NewGuid();

        var result = await useCases.ResolveActiveAsync(
            new ResolveProdutosCommand([id, id]),
            CancellationToken.None);

        Assert.Equal(Errors.DuplicateProductInLookup, result.Error);
        Assert.Null(repository.LastResolvedIds);
    }

    [Fact]
    public void Cursor_RoundTripsMaximumLengthUnicodeCode()
    {
        var code = ProdutoCodigo.Create(new string('\u754C', ProdutoCodigo.MaxLength));

        var encoded = CursorCodec.Encode(code.Value!);
        var decoded = CursorCodec.Decode(encoded);

        Assert.True(decoded.IsSuccess);
        Assert.Equal(code.Value, decoded.Value);
    }

    [Fact]
    public void Cursor_RejectsInvalidUtf8InsteadOfReplacingBytes()
    {
        var decoded = CursorCodec.Decode("djE6_w");

        Assert.True(decoded.IsFailure);
        Assert.Equal(Errors.InvalidCursor, decoded.Error);
    }

    private static ProdutoUseCases CreateUseCases(FakeProdutoRepository repository) =>
        new(repository, new FixedTimeProvider(Now));

    private static Produto Product(string code, int saldo, long version) =>
        Produto.Restore(Guid.NewGuid(), code, "Produto", saldo, version, Now, Now, null).Value!;

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeProdutoRepository : IProdutoRepository
    {
        public int CreateCalls { get; private set; }
        public int ListCalls { get; private set; }
        public int LastTake { get; private set; }
        public (Guid Id, long Version, int Quantity)? LastStockUpdate { get; private set; }
        public IReadOnlyList<Produto> Products { get; init; } = [];
        public Result<Produto>? UpdateSaldoResult { get; init; }
        public Result<IReadOnlyList<Produto>> ResolveResult { get; init; } =
            Result<IReadOnlyList<Produto>>.Success([]);
        public IReadOnlyCollection<Guid>? LastResolvedIds { get; private set; }

        public Task<Result<Produto>> CreateAsync(Produto produto, CancellationToken cancellationToken)
        {
            CreateCalls++;
            return Task.FromResult(Result<Produto>.Success(produto));
        }

        public Task<Result<Produto>> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Result<Produto>.Failure(Errors.ProductNotFound));

        public Task<Result<IReadOnlyList<Produto>>> ResolveActiveByIdsAsync(
            IReadOnlyCollection<Guid> ids,
            CancellationToken cancellationToken)
        {
            LastResolvedIds = ids.ToArray();
            return Task.FromResult(ResolveResult);
        }

        public Task<Result<IReadOnlyList<Produto>>> ListActiveAsync(
            ProdutoCodigo? afterCodigo,
            int take,
            CancellationToken cancellationToken)
        {
            ListCalls++;
            LastTake = take;
            return Task.FromResult(Result<IReadOnlyList<Produto>>.Success(Products));
        }

        public Task<Result<Produto>> UpdateDetailsAsync(
            Guid id,
            ProdutoCodigo codigo,
            ProdutoDescricao descricao,
            long expectedVersion,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result<Produto>.Failure(Errors.ProductNotFound));

        public Task<Result<Produto>> UpdateSaldoAsync(
            Guid id,
            long expectedVersion,
            int quantidade,
            CancellationToken cancellationToken)
        {
            LastStockUpdate = (id, expectedVersion, quantidade);
            return Task.FromResult(UpdateSaldoResult ?? Result<Produto>.Failure(Errors.ProductNotFound));
        }

        public Task<Result> SoftDeleteAsync(
            Guid id,
            long expectedVersion,
            CancellationToken cancellationToken) =>
            Task.FromResult(Result.Failure(Errors.ProductNotFound));
    }
}
