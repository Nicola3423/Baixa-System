using Estoque.Domain.Common;
using Estoque.Domain.Entities;

namespace Estoque.Domain.Tests;

public sealed class ProdutoTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _timeProvider = new FixedTimeProvider(Now);

    [Fact]
    public void Create_NormalizesInputAndStartsAtVersionOne()
    {
        var result = Produto.Create("  SKU-001  ", "  Produto teste  ", 10, _timeProvider);

        Assert.True(result.IsSuccess);
        Assert.NotEqual(Guid.Empty, result.Value!.Id);
        Assert.Equal("SKU-001", result.Value.Codigo.Value);
        Assert.Equal("Produto teste", result.Value.Descricao.Value);
        Assert.Equal(10, result.Value.Saldo);
        Assert.Equal(1, result.Value.Version);
        Assert.Equal(Now, result.Value.CreatedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_RejectsMissingCode(string? code)
    {
        var result = Produto.Create(code, "Produto", 0, _timeProvider);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidProductCode, result.Error);
    }

    [Fact]
    public void Create_RejectsCodeAboveDatabaseLimit()
    {
        var result = Produto.Create(new string('A', 65), "Produto", 0, _timeProvider);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidProductCode, result.Error);
    }

    [Fact]
    public void Create_RejectsNegativeStock()
    {
        var result = Produto.Create("SKU", "Produto", -1, _timeProvider);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidStock, result.Error);
    }

    [Fact]
    public void Restore_RejectsNonPositiveVersion()
    {
        var result = Produto.Restore(
            Guid.NewGuid(),
            "SKU",
            "Produto",
            0,
            0,
            Now,
            Now,
            null);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidVersion, result.Error);
    }

    [Fact]
    public void Restore_RejectsDeletionBeforeCreation()
    {
        var result = Produto.Restore(
            Guid.NewGuid(),
            "SKU",
            "Produto",
            0,
            1,
            Now,
            Now,
            Now.AddSeconds(-1));

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidDeletionDate, result.Error);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

