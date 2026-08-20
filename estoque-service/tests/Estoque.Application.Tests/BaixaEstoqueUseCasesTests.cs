using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;

namespace Estoque.Application.Tests;

public sealed class BaixaEstoqueUseCasesTests
{
    [Fact]
    public async Task Execute_AggregatesDuplicatesAndOrdersProductsBeforeRepositoryCall()
    {
        var firstId = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("20000000-0000-0000-0000-000000000002");
        var repository = new FakeBaixaRepository();
        var useCases = new BaixaEstoqueUseCases(repository);

        var result = await useCases.ExecuteAsync(
            new BaixaEstoqueCommand(
                Guid.NewGuid(),
                "nf-impressao:123",
                [
                    new BaixaEstoqueItemCommand(secondId, 2),
                    new BaixaEstoqueItemCommand(firstId, 1),
                    new BaixaEstoqueItemCommand(secondId, 3),
                ]),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [new BaixaEstoqueItem(firstId, 1), new BaixaEstoqueItem(secondId, 5)],
            repository.LastItems);
        Assert.Matches("^[0-9a-f]{64}$", repository.LastRequestHash);
    }

    [Fact]
    public async Task Execute_CanonicalHashIsIndependentFromItemOrderAndDuplicates()
    {
        var operationId = Guid.NewGuid();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var repository = new FakeBaixaRepository();
        var useCases = new BaixaEstoqueUseCases(repository);

        await useCases.ExecuteAsync(
            new BaixaEstoqueCommand(
                operationId,
                "same-key",
                [
                    new BaixaEstoqueItemCommand(firstId, 1),
                    new BaixaEstoqueItemCommand(secondId, 2),
                    new BaixaEstoqueItemCommand(firstId, 3),
                ]),
            CancellationToken.None);
        var firstHash = repository.LastRequestHash;

        await useCases.ExecuteAsync(
            new BaixaEstoqueCommand(
                operationId,
                "same-key",
                [
                    new BaixaEstoqueItemCommand(firstId, 4),
                    new BaixaEstoqueItemCommand(secondId, 2),
                ]),
            CancellationToken.None);

        Assert.Equal(firstHash, repository.LastRequestHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Execute_RejectsMissingIdempotencyKey(string? key)
    {
        var repository = new FakeBaixaRepository();
        var useCases = new BaixaEstoqueUseCases(repository);

        var result = await useCases.ExecuteAsync(
            new BaixaEstoqueCommand(
                Guid.NewGuid(),
                key,
                [new BaixaEstoqueItemCommand(Guid.NewGuid(), 1)]),
            CancellationToken.None);

        Assert.Equal(Errors.InvalidIdempotencyKey, result.Error);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task Execute_RejectsQuantityOverflowAfterAggregation()
    {
        var productId = Guid.NewGuid();
        var repository = new FakeBaixaRepository();
        var useCases = new BaixaEstoqueUseCases(repository);

        var result = await useCases.ExecuteAsync(
            new BaixaEstoqueCommand(
                Guid.NewGuid(),
                "key",
                [
                    new BaixaEstoqueItemCommand(productId, int.MaxValue),
                    new BaixaEstoqueItemCommand(productId, 1),
                ]),
            CancellationToken.None);

        Assert.Equal(Errors.InvalidDebitQuantity, result.Error);
        Assert.Equal(0, repository.Calls);
    }

    private sealed class FakeBaixaRepository : IEstoqueBaixaRepository
    {
        public int Calls { get; private set; }
        public string? LastRequestHash { get; private set; }
        public IReadOnlyList<BaixaEstoqueItem>? LastItems { get; private set; }

        public Task<Result<BaixaEstoqueResultado>> DebitBatchAsync(
            Guid operacaoId,
            string idempotencyKey,
            string requestHash,
            IReadOnlyList<BaixaEstoqueItem> itens,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastRequestHash = requestHash;
            LastItems = itens;
            var receipt = new BaixaEstoqueResultado(
                operacaoId,
                itens.Select(item => new BaixaEstoqueItemResultado(
                    item.ProdutoId,
                    10 - item.Quantidade,
                    2)).ToArray(),
                Replayed: false);
            return Task.FromResult(Result<BaixaEstoqueResultado>.Success(receipt));
        }
    }
}
