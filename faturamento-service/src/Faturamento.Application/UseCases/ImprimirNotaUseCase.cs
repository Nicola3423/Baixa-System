using System.Security.Cryptography;
using System.Text;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;

namespace Faturamento.Application.UseCases;

public interface IImprimirNotaUseCase
{
    Task<Result<ImprimirNotaResult>> ExecuteAsync(
        Guid notaId,
        string? idempotencyKey,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken);
}

public sealed class ImprimirNotaUseCase : IImprimirNotaUseCase
{
    public const string IdempotencyScope = "notas-fiscais.imprimir";
    public const int IdempotencyKeyMaxLength = 255;

    private readonly IImpressaoRepository _repository;
    private readonly IEstoqueClient _estoqueClient;

    public ImprimirNotaUseCase(
        IImpressaoRepository repository,
        IEstoqueClient estoqueClient)
    {
        _repository = repository;
        _estoqueClient = estoqueClient;
    }

    public async Task<Result<ImprimirNotaResult>> ExecuteAsync(
        Guid notaId,
        string? idempotencyKey,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        if (notaId == Guid.Empty)
        {
            return Result<ImprimirNotaResult>.Failure(Errors.InvalidInvoiceId);
        }

        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Result<ImprimirNotaResult>.Failure(Errors.RequiredIdempotencyKey);
        }

        var normalizedKey = idempotencyKey.Trim();
        if (normalizedKey.Length > IdempotencyKeyMaxLength || normalizedKey.Any(char.IsControl))
        {
            return Result<ImprimirNotaResult>.Failure(Errors.InvalidIdempotencyKey);
        }

        var requestHash = ComputeRequestHash(notaId);
        var claim = await _repository.TryClaimAsync(
            notaId,
            IdempotencyScope,
            normalizedKey,
            requestHash,
            cancellationToken).ConfigureAwait(false);
        if (claim.IsFailure)
        {
            return Result<ImprimirNotaResult>.Failure(claim.Error);
        }

        var nota = claim.Value!.NotaFiscal;
        if (claim.Value.Replayed)
        {
            return Result<ImprimirNotaResult>.Success(ToResult(nota, replayed: true));
        }

        var printable = nota.ValidateForPrinting();
        if (printable.IsFailure)
        {
            await ReleaseClaimAsync(
                notaId,
                normalizedKey,
                requestHash,
                printable.Error).ConfigureAwait(false);
            return Result<ImprimirNotaResult>.Failure(printable.Error);
        }

        var stockItems = AggregateItems(nota.Itens);
        if (stockItems.IsFailure)
        {
            await ReleaseClaimAsync(
                notaId,
                normalizedKey,
                requestHash,
                stockItems.Error).ConfigureAwait(false);
            return Result<ImprimirNotaResult>.Failure(stockItems.Error);
        }

        var stockRequest = new BaixaEstoqueRequest(
            notaId,
            CreateDownstreamIdempotencyKey(notaId),
            stockItems.Value!);
        var stockResult = await _estoqueClient.BaixarAsync(
            stockRequest,
            correlationId,
            authorization,
            cancellationToken).ConfigureAwait(false);
        if (stockResult.IsFailure)
        {
            if (IsConfirmedStockRejection(stockResult.Error))
            {
                await ReleaseClaimAsync(
                    notaId,
                    normalizedKey,
                    requestHash,
                    stockResult.Error).ConfigureAwait(false);
            }
            else
            {
                await MakeClaimRetryableAsync(
                    notaId,
                    normalizedKey,
                    requestHash).ConfigureAwait(false);
            }

            return Result<ImprimirNotaResult>.Failure(stockResult.Error);
        }

        var completed = await _repository.CompleteAsync(
            notaId,
            IdempotencyScope,
            normalizedKey,
            requestHash,
            cancellationToken).ConfigureAwait(false);
        return completed.IsSuccess
            ? Result<ImprimirNotaResult>.Success(ToResult(completed.Value!, replayed: false))
            : Result<ImprimirNotaResult>.Failure(completed.Error);
    }

    public static string CreateDownstreamIdempotencyKey(Guid notaId) =>
        $"nf-impressao:{notaId:D}";

    internal static string ComputeRequestHash(Guid notaId)
    {
        var canonicalRequest = $"POST\n/notas/{notaId:D}/imprimir";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task ReleaseClaimAsync(
        Guid notaId,
        string idempotencyKey,
        string requestHash,
        Error reason)
    {
        // Cleanup must not inherit an already-cancelled HTTP request. The repository
        // still applies its own five-second wall-clock deadline.
        await _repository.FailAsync(
            notaId,
            IdempotencyScope,
            idempotencyKey,
            requestHash,
            reason,
            CancellationToken.None).ConfigureAwait(false);
    }

    private async Task MakeClaimRetryableAsync(
        Guid notaId,
        string idempotencyKey,
        string requestHash)
    {
        // Timeout, cancellation and transport failures cannot prove whether the
        // remote stock transaction committed. Keep PROCESSING so invoice edits
        // remain blocked, but expire the lease for an immediate safe replay.
        await _repository.MakeClaimRetryableAsync(
            notaId,
            IdempotencyScope,
            idempotencyKey,
            requestHash,
            CancellationToken.None).ConfigureAwait(false);
    }

    private static bool IsConfirmedStockRejection(Error error) =>
        error.Type is ErrorType.Validation or ErrorType.InsufficientStock;

    private static Result<IReadOnlyList<BaixaEstoqueItem>> AggregateItems(
        IReadOnlyList<ItemNota> items)
    {
        var aggregated = new List<BaixaEstoqueItem>();
        foreach (var group in items.GroupBy(item => item.ProdutoId))
        {
            var quantity = group.Sum(item => (long)item.Quantidade);
            if (quantity is <= 0 or > int.MaxValue)
            {
                return Result<IReadOnlyList<BaixaEstoqueItem>>.Failure(
                    Errors.InvalidItemQuantity);
            }

            aggregated.Add(new BaixaEstoqueItem(group.Key, (int)quantity));
        }

        return Result<IReadOnlyList<BaixaEstoqueItem>>.Success(aggregated);
    }

    private static ImprimirNotaResult ToResult(NotaFiscal nota, bool replayed) => new(
        nota.Id,
        nota.Numero,
        nota.Status,
        nota.FechadaAt,
        replayed);
}
