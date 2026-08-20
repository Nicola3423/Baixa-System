using Faturamento.Domain.Common;

namespace Faturamento.Domain.Entities;

public sealed class ItemNota
{
    public const int ProductCodeMaxLength = 64;
    public const int ProductDescriptionMaxLength = 255;

    private ItemNota(
        Guid id,
        Guid notaFiscalId,
        Guid produtoId,
        string produtoCodigo,
        string produtoDescricao,
        int quantidade,
        DateTimeOffset createdAt)
    {
        Id = id;
        NotaFiscalId = notaFiscalId;
        ProdutoId = produtoId;
        ProdutoCodigo = produtoCodigo;
        ProdutoDescricao = produtoDescricao;
        Quantidade = quantidade;
        CreatedAt = createdAt;
    }

    public Guid Id { get; }

    public Guid NotaFiscalId { get; }

    public Guid ProdutoId { get; }

    public string ProdutoCodigo { get; }

    public string ProdutoDescricao { get; }

    public int Quantidade { get; }

    public DateTimeOffset CreatedAt { get; }

    public static Result<ItemNota> Restore(
        Guid id,
        Guid notaFiscalId,
        Guid produtoId,
        string? produtoCodigo,
        string? produtoDescricao,
        int quantidade,
        DateTimeOffset createdAt)
    {
        if (id == Guid.Empty)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemId);
        }

        if (notaFiscalId == Guid.Empty)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemInvoiceId);
        }

        if (produtoId == Guid.Empty)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemProductId);
        }

        var normalizedCode = produtoCodigo?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedCode) ||
            normalizedCode.Length > ProductCodeMaxLength)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemProductCode);
        }

        var normalizedDescription = produtoDescricao?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedDescription) ||
            normalizedDescription.Length > ProductDescriptionMaxLength)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemProductDescription);
        }

        if (quantidade <= 0)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemQuantity);
        }

        if (createdAt == default)
        {
            return Result<ItemNota>.Failure(Errors.InvalidItemDates);
        }

        return Result<ItemNota>.Success(new ItemNota(
            id,
            notaFiscalId,
            produtoId,
            normalizedCode,
            normalizedDescription,
            quantidade,
            createdAt));
    }
}
