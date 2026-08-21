using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.UseCases;

public sealed class NotaUseCases
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;
    public const int MaxItems = 100;

    private readonly INotaRepository _repository;
    private readonly IEstoqueClient _estoqueClient;
    private readonly TimeProvider _timeProvider;

    public NotaUseCases(
        INotaRepository repository,
        IEstoqueClient estoqueClient,
        TimeProvider timeProvider)
    {
        _repository = repository;
        _estoqueClient = estoqueClient;
        _timeProvider = timeProvider;
    }

    public async Task<Result<NotaFiscalDto>> CreateAsync(
        CreateNotaCommand command,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        var notaId = Guid.NewGuid();
        var now = _timeProvider.GetUtcNow();
        var items = await ResolveAndBuildItemsAsync(
            notaId,
            command.Itens,
            now,
            correlationId,
            authorization,
            cancellationToken).ConfigureAwait(false);
        if (items.IsFailure)
        {
            return Result<NotaFiscalDto>.Failure(items.Error);
        }

        var created = await _repository.CreateAsync(
            notaId,
            items.Value!,
            now,
            cancellationToken).ConfigureAwait(false);
        return created.IsSuccess
            ? Result<NotaFiscalDto>.Success(ToDto(created.Value!))
            : Result<NotaFiscalDto>.Failure(created.Error);
    }

    public async Task<Result<NotaFiscalDto>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return Result<NotaFiscalDto>.Failure(Errors.InvalidInvoiceId);
        }

        var result = await _repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Result<NotaFiscalDto>.Success(ToDto(result.Value!))
            : Result<NotaFiscalDto>.Failure(result.Error);
    }

    public async Task<Result<NotaPageDto>> ListAsync(
        ListNotasQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Limit is < 1 or > MaxPageSize)
        {
            return Result<NotaPageDto>.Failure(Errors.InvalidCursor);
        }

        var decoded = NotaCursorCodec.Decode(query.Cursor);
        if (decoded.IsFailure)
        {
            return Result<NotaPageDto>.Failure(decoded.Error);
        }

        var result = await _repository.ListAsync(
            decoded.Value,
            query.Limit + 1,
            cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return Result<NotaPageDto>.Failure(result.Error);
        }

        var hasMore = result.Value!.Count > query.Limit;
        var pageItems = result.Value.Take(query.Limit).ToArray();
        var nextCursor = hasMore && pageItems.Length > 0
            ? NotaCursorCodec.Encode(pageItems[^1].Numero)
            : null;
        return Result<NotaPageDto>.Success(new NotaPageDto(
            pageItems.Select(ToDto).ToArray(),
            nextCursor,
            hasMore));
    }

    public async Task<Result<NotaFiscalDto>> UpdateAsync(
        UpdateNotaCommand command,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        if (command.Id == Guid.Empty)
        {
            return Result<NotaFiscalDto>.Failure(Errors.InvalidInvoiceId);
        }

        var now = _timeProvider.GetUtcNow();
        var items = await ResolveAndBuildItemsAsync(
            command.Id,
            command.Itens,
            now,
            correlationId,
            authorization,
            cancellationToken).ConfigureAwait(false);
        if (items.IsFailure)
        {
            return Result<NotaFiscalDto>.Failure(items.Error);
        }

        var updated = await _repository.ReplaceItemsAsync(
            command.Id,
            items.Value!,
            now,
            cancellationToken).ConfigureAwait(false);
        return updated.IsSuccess
            ? Result<NotaFiscalDto>.Success(ToDto(updated.Value!))
            : Result<NotaFiscalDto>.Failure(updated.Error);
    }

    public Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        id == Guid.Empty
            ? Task.FromResult(Result.Failure(Errors.InvalidInvoiceId))
            : _repository.DeleteAsync(id, cancellationToken);

    private async Task<Result<IReadOnlyList<ItemNota>>> ResolveAndBuildItemsAsync(
        Guid notaId,
        IReadOnlyList<NotaItemCommand>? commands,
        DateTimeOffset now,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        if (commands is null || commands.Count == 0)
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(Errors.InvoiceHasNoItems);
        }

        if (commands.Count > MaxItems)
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(Errors.TooManyInvoiceItems);
        }

        if (commands.Select(item => item.ProdutoId).Distinct().Count() != commands.Count)
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(Errors.DuplicateItemProduct);
        }

        if (commands.Any(command => command.ProdutoId == Guid.Empty))
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(Errors.InvalidItemProductId);
        }

        if (commands.Any(command => command.Quantidade <= 0))
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(Errors.InvalidItemQuantity);
        }

        // The stock service owns product metadata. Client-supplied code and
        // description are intentionally ignored and never reach persistence.
        // This network operation completes before the repository opens its
        // short database transaction.
        var resolved = await _estoqueClient.ResolverProdutosAsync(
            commands.Select(command => command.ProdutoId).ToArray(),
            correlationId,
            authorization,
            cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(resolved.Error);
        }

        var snapshots = resolved.Value!
            .GroupBy(snapshot => snapshot.Id)
            .ToDictionary(group => group.Key, group => group.First());
        if (snapshots.Count != commands.Count)
        {
            return Result<IReadOnlyList<ItemNota>>.Failure(Errors.StockProductNotFound);
        }

        var items = new List<ItemNota>(commands.Count);
        foreach (var command in commands)
        {
            if (!snapshots.TryGetValue(command.ProdutoId, out var snapshot))
            {
                return Result<IReadOnlyList<ItemNota>>.Failure(Errors.StockProductNotFound);
            }

            var item = ItemNota.Restore(
                Guid.NewGuid(),
                notaId,
                command.ProdutoId,
                snapshot.Codigo,
                snapshot.Descricao,
                command.Quantidade,
                now);
            if (item.IsFailure)
            {
                return Result<IReadOnlyList<ItemNota>>.Failure(item.Error);
            }

            items.Add(item.Value!);
        }

        return Result<IReadOnlyList<ItemNota>>.Success(items);
    }

    private static NotaFiscalDto ToDto(NotaFiscal nota) => new(
        nota.Id,
        nota.Numero,
        nota.Status.ToDatabaseValue(),
        nota.Itens.Select(item => new ItemNotaDto(
            item.Id,
            item.ProdutoId,
            item.ProdutoCodigo,
            item.ProdutoDescricao,
            item.Quantidade)).ToArray(),
        nota.CreatedAt,
        nota.UpdatedAt,
        nota.FechadaAt);
}
