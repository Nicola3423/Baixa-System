using Faturamento.Domain.Common;
using Faturamento.Domain.Enums;

namespace Faturamento.Domain.Entities;

public sealed class NotaFiscal
{
    private NotaFiscal(
        Guid id,
        long numero,
        StatusNF status,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? fechadaAt)
    {
        Id = id;
        Numero = numero;
        Status = status;
        Itens = itens;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        FechadaAt = fechadaAt;
    }

    public Guid Id { get; }

    public long Numero { get; }

    public StatusNF Status { get; }

    public IReadOnlyList<ItemNota> Itens { get; }

    public DateTimeOffset CreatedAt { get; }

    public DateTimeOffset UpdatedAt { get; }

    public DateTimeOffset? FechadaAt { get; }

    public static Result<NotaFiscal> Restore(
        Guid id,
        long numero,
        StatusNF status,
        IEnumerable<ItemNota>? itens,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? fechadaAt)
    {
        if (id == Guid.Empty)
        {
            return Result<NotaFiscal>.Failure(Errors.InvalidInvoiceId);
        }

        if (numero <= 0)
        {
            return Result<NotaFiscal>.Failure(Errors.InvalidInvoiceNumber);
        }

        if (!Enum.IsDefined(status))
        {
            return Result<NotaFiscal>.Failure(Errors.InvalidInvoiceStatus);
        }

        if (createdAt == default || updatedAt < createdAt)
        {
            return Result<NotaFiscal>.Failure(Errors.InvalidInvoiceDates);
        }

        if ((status == StatusNF.Aberta && fechadaAt.HasValue) ||
            (status == StatusNF.Fechada && !fechadaAt.HasValue) ||
            (fechadaAt.HasValue && fechadaAt.Value < createdAt))
        {
            return Result<NotaFiscal>.Failure(Errors.InvalidInvoiceDates);
        }

        var itemArray = itens?.ToArray() ?? [];
        if (itemArray.Any(item => item.NotaFiscalId != id))
        {
            return Result<NotaFiscal>.Failure(Errors.ItemInvoiceMismatch);
        }

        return Result<NotaFiscal>.Success(new NotaFiscal(
            id,
            numero,
            status,
            Array.AsReadOnly(itemArray),
            createdAt,
            updatedAt,
            fechadaAt));
    }

    public Result ValidateForPrinting()
    {
        if (Status != StatusNF.Aberta)
        {
            return Result.Failure(Errors.InvoiceNotOpen);
        }

        return Itens.Count == 0
            ? Result.Failure(Errors.InvoiceHasNoItems)
            : Result.Success();
    }

    public Result<NotaFiscal> Fechar(DateTimeOffset now)
    {
        var printable = ValidateForPrinting();
        if (printable.IsFailure)
        {
            return Result<NotaFiscal>.Failure(printable.Error);
        }

        if (now < CreatedAt)
        {
            return Result<NotaFiscal>.Failure(Errors.InvalidInvoiceDates);
        }

        return Result<NotaFiscal>.Success(new NotaFiscal(
            Id,
            Numero,
            StatusNF.Fechada,
            Itens,
            CreatedAt,
            now,
            now));
    }
}
