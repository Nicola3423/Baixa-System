using Estoque.Domain.Common;

namespace Estoque.Domain.ValueObjects;

public sealed record ProdutoDescricao
{
    public const int MaxLength = 255;

    private ProdutoDescricao(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<ProdutoDescricao> Create(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) || normalized.Length > MaxLength
            ? Result<ProdutoDescricao>.Failure(Errors.InvalidProductDescription)
            : Result<ProdutoDescricao>.Success(new ProdutoDescricao(normalized));
    }

    public override string ToString() => Value;
}

