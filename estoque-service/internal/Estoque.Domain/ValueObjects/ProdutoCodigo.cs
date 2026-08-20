using Estoque.Domain.Common;

namespace Estoque.Domain.ValueObjects;

public sealed record ProdutoCodigo
{
    public const int MaxLength = 64;

    private ProdutoCodigo(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<ProdutoCodigo> Create(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) || normalized.Length > MaxLength
            ? Result<ProdutoCodigo>.Failure(Errors.InvalidProductCode)
            : Result<ProdutoCodigo>.Success(new ProdutoCodigo(normalized));
    }

    public override string ToString() => Value;
}

