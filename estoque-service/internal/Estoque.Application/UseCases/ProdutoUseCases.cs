using Estoque.Application.DTOs;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;

namespace Estoque.Application.UseCases;

public sealed class ProdutoUseCases
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    private readonly IProdutoRepository _repository;
    private readonly TimeProvider _timeProvider;

    public ProdutoUseCases(IProdutoRepository repository, TimeProvider timeProvider)
    {
        _repository = repository;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ProdutoDto>> CreateAsync(
        CreateProdutoCommand command,
        CancellationToken cancellationToken)
    {
        var produto = Produto.Create(command.Codigo, command.Descricao, command.Saldo, _timeProvider);
        if (produto.IsFailure)
        {
            return Result<ProdutoDto>.Failure(produto.Error);
        }

        var created = await _repository.CreateAsync(produto.Value!, cancellationToken).ConfigureAwait(false);
        return Map(created);
    }

    public async Task<Result<ProdutoDto>> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return Result<ProdutoDto>.Failure(Errors.InvalidProductId);
        }

        var produto = await _repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        return Map(produto);
    }

    public async Task<Result<ResolveProdutosDto>> ResolveActiveAsync(
        ResolveProdutosCommand command,
        CancellationToken cancellationToken)
    {
        if (command.ProdutoIds is null || command.ProdutoIds.Count == 0)
        {
            return Result<ResolveProdutosDto>.Failure(Errors.EmptyProductLookup);
        }

        if (command.ProdutoIds.Count > MaxPageSize)
        {
            return Result<ResolveProdutosDto>.Failure(Errors.TooManyProductsInLookup);
        }

        if (command.ProdutoIds.Any(id => id == Guid.Empty))
        {
            return Result<ResolveProdutosDto>.Failure(Errors.InvalidProductId);
        }

        if (command.ProdutoIds.Distinct().Count() != command.ProdutoIds.Count)
        {
            return Result<ResolveProdutosDto>.Failure(Errors.DuplicateProductInLookup);
        }

        var resolved = await _repository.ResolveActiveByIdsAsync(
            command.ProdutoIds,
            cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return Result<ResolveProdutosDto>.Failure(resolved.Error);
        }

        return Result<ResolveProdutosDto>.Success(new ResolveProdutosDto(
            resolved.Value!
                .Select(produto => new ProdutoSnapshotDto(
                    produto.Id,
                    produto.Codigo.Value,
                    produto.Descricao.Value))
                .ToArray()));
    }

    public async Task<Result<ProdutoPageDto>> ListAsync(
        ListProdutosQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Limit is < 1 or > MaxPageSize)
        {
            return Result<ProdutoPageDto>.Failure(Errors.InvalidPageSize);
        }

        var cursor = CursorCodec.Decode(query.Cursor);
        if (cursor.IsFailure)
        {
            return Result<ProdutoPageDto>.Failure(cursor.Error);
        }

        var listed = await _repository
            .ListActiveAsync(cursor.Value, query.Limit + 1, cancellationToken)
            .ConfigureAwait(false);
        if (listed.IsFailure)
        {
            return Result<ProdutoPageDto>.Failure(listed.Error);
        }

        var hasMore = listed.Value!.Count > query.Limit;
        var pageItems = listed.Value.Take(query.Limit).ToArray();
        var nextCursor = hasMore && pageItems.Length > 0
            ? CursorCodec.Encode(pageItems[^1].Codigo)
            : null;

        return Result<ProdutoPageDto>.Success(new ProdutoPageDto(
            pageItems.Select(ToDto).ToArray(),
            nextCursor,
            hasMore));
    }

    public async Task<Result<ProdutoDto>> UpdateAsync(
        UpdateProdutoCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Id == Guid.Empty)
        {
            return Result<ProdutoDto>.Failure(Errors.InvalidProductId);
        }

        if (command.ExpectedVersion <= 0)
        {
            return Result<ProdutoDto>.Failure(Errors.InvalidVersion);
        }

        var codigo = ProdutoCodigo.Create(command.Codigo);
        if (codigo.IsFailure)
        {
            return Result<ProdutoDto>.Failure(codigo.Error);
        }

        var descricao = ProdutoDescricao.Create(command.Descricao);
        if (descricao.IsFailure)
        {
            return Result<ProdutoDto>.Failure(descricao.Error);
        }

        var updated = await _repository.UpdateDetailsAsync(
            command.Id,
            codigo.Value!,
            descricao.Value!,
            command.ExpectedVersion,
            cancellationToken).ConfigureAwait(false);

        return Map(updated);
    }

    public async Task<Result<ProdutoDto>> UpdateSaldoAsync(
        UpdateSaldoCommand command,
        CancellationToken cancellationToken)
    {
        if (command.Id == Guid.Empty)
        {
            return Result<ProdutoDto>.Failure(Errors.InvalidProductId);
        }

        if (command.ExpectedVersion <= 0)
        {
            return Result<ProdutoDto>.Failure(Errors.InvalidVersion);
        }

        if (command.Quantidade <= 0)
        {
            return Result<ProdutoDto>.Failure(Errors.InvalidDebitQuantity);
        }

        var updated = await _repository.UpdateSaldoAsync(
            command.Id,
            command.ExpectedVersion,
            command.Quantidade,
            cancellationToken).ConfigureAwait(false);

        return Map(updated);
    }

    public Task<Result> DeleteAsync(DeleteProdutoCommand command, CancellationToken cancellationToken)
    {
        if (command.Id == Guid.Empty)
        {
            return Task.FromResult(Result.Failure(Errors.InvalidProductId));
        }

        if (command.ExpectedVersion <= 0)
        {
            return Task.FromResult(Result.Failure(Errors.InvalidVersion));
        }

        return _repository.SoftDeleteAsync(command.Id, command.ExpectedVersion, cancellationToken);
    }

    private static Result<ProdutoDto> Map(Result<Produto> result) => result.IsSuccess
        ? Result<ProdutoDto>.Success(ToDto(result.Value!))
        : Result<ProdutoDto>.Failure(result.Error);

    private static ProdutoDto ToDto(Produto produto) => new(
        produto.Id,
        produto.Codigo.Value,
        produto.Descricao.Value,
        produto.Saldo,
        produto.Version,
        produto.CreatedAt,
        produto.UpdatedAt);
}
