using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Domain.Tests;

public sealed class NotaFiscalTests
{
    private static readonly DateTimeOffset CreatedAt =
        new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Restore_AcceptsConsistentOpenInvoice()
    {
        var invoiceId = Guid.NewGuid();
        var item = Item(invoiceId);

        var result = NotaFiscal.Restore(
            invoiceId,
            42,
            StatusNF.Aberta,
            [item],
            CreatedAt,
            CreatedAt,
            null);

        Assert.True(result.IsSuccess);
        Assert.Equal(StatusNF.Aberta, result.Value!.Status);
        Assert.Single(result.Value.Itens);
    }

    [Fact]
    public void Restore_RejectsItemFromAnotherInvoice()
    {
        var result = NotaFiscal.Restore(
            Guid.NewGuid(),
            42,
            StatusNF.Aberta,
            [Item(Guid.NewGuid())],
            CreatedAt,
            CreatedAt,
            null);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.ItemInvoiceMismatch, result.Error);
    }

    [Theory]
    [InlineData(StatusNF.Aberta, true)]
    [InlineData(StatusNF.Fechada, false)]
    public void Restore_EnforcesClosingDateForStatus(StatusNF status, bool hasClosingDate)
    {
        var invoiceId = Guid.NewGuid();
        var result = NotaFiscal.Restore(
            invoiceId,
            42,
            status,
            [Item(invoiceId)],
            CreatedAt,
            CreatedAt,
            hasClosingDate ? CreatedAt : null);

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvalidInvoiceDates, result.Error);
    }

    [Fact]
    public void ValidateForPrinting_RejectsInvoiceWithoutItems()
    {
        var invoice = NotaFiscal.Restore(
            Guid.NewGuid(),
            42,
            StatusNF.Aberta,
            [],
            CreatedAt,
            CreatedAt,
            null).Value!;

        var result = invoice.ValidateForPrinting();

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvoiceHasNoItems, result.Error);
    }

    [Fact]
    public void Fechar_TransitionsOpenInvoiceAndPreservesItems()
    {
        var invoiceId = Guid.NewGuid();
        var invoice = NotaFiscal.Restore(
            invoiceId,
            42,
            StatusNF.Aberta,
            [Item(invoiceId)],
            CreatedAt,
            CreatedAt,
            null).Value!;
        var closedAt = CreatedAt.AddMinutes(1);

        var result = invoice.Fechar(closedAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(StatusNF.Fechada, result.Value!.Status);
        Assert.Equal(closedAt, result.Value.FechadaAt);
        Assert.Equal(closedAt, result.Value.UpdatedAt);
        Assert.Single(result.Value.Itens);
    }

    [Fact]
    public void Fechar_RejectsAlreadyClosedInvoice()
    {
        var invoiceId = Guid.NewGuid();
        var invoice = NotaFiscal.Restore(
            invoiceId,
            42,
            StatusNF.Fechada,
            [Item(invoiceId)],
            CreatedAt,
            CreatedAt,
            CreatedAt).Value!;

        var result = invoice.Fechar(CreatedAt.AddMinutes(1));

        Assert.True(result.IsFailure);
        Assert.Equal(Errors.InvoiceNotOpen, result.Error);
    }

    [Theory]
    [InlineData("ABERTA", StatusNF.Aberta)]
    [InlineData("FECHADA", StatusNF.Fechada)]
    public void StatusStorage_RoundTripsDatabaseValues(string stored, StatusNF expected)
    {
        Assert.True(StatusNFStorage.TryParse(stored, out var parsed));
        Assert.Equal(expected, parsed);
        Assert.Equal(stored, parsed.ToDatabaseValue());
    }

    [Fact]
    public void ItemRestore_RejectsNonPositiveQuantity()
    {
        var item = ItemNota.Restore(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "SKU-1",
            "Produto",
            0,
            CreatedAt);

        Assert.True(item.IsFailure);
        Assert.Equal(Errors.InvalidItemQuantity, item.Error);
    }

    private static ItemNota Item(Guid invoiceId, int quantity = 2) =>
        ItemNota.Restore(
            Guid.NewGuid(),
            invoiceId,
            Guid.NewGuid(),
            "SKU-1",
            "Produto",
            quantity,
            CreatedAt).Value!;
}
