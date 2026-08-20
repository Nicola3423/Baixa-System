using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Estoque.Application.DTOs;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;

namespace Estoque.Application.UseCases;

public sealed class BaixaEstoqueUseCases
{
    public const int MaximumIdempotencyKeyLength = 255;

    private readonly IEstoqueBaixaRepository _repository;

    public BaixaEstoqueUseCases(IEstoqueBaixaRepository repository)
    {
        _repository = repository;
    }

    public async Task<Result<BaixaEstoqueDto>> ExecuteAsync(
        BaixaEstoqueCommand command,
        CancellationToken cancellationToken)
    {
        if (command.OperacaoId == Guid.Empty)
        {
            return Result<BaixaEstoqueDto>.Failure(Errors.InvalidOperationId);
        }

        if (!IsValidIdempotencyKey(command.IdempotencyKey))
        {
            return Result<BaixaEstoqueDto>.Failure(Errors.InvalidIdempotencyKey);
        }

        if (command.Itens is null || command.Itens.Count == 0)
        {
            return Result<BaixaEstoqueDto>.Failure(Errors.EmptyDebitItems);
        }

        var quantities = new Dictionary<Guid, long>();
        foreach (var item in command.Itens)
        {
            if (item.ProdutoId == Guid.Empty)
            {
                return Result<BaixaEstoqueDto>.Failure(Errors.InvalidProductId);
            }

            if (item.Quantidade <= 0)
            {
                return Result<BaixaEstoqueDto>.Failure(Errors.InvalidDebitQuantity);
            }

            quantities.TryGetValue(item.ProdutoId, out var accumulated);
            var total = accumulated + item.Quantidade;
            if (total > int.MaxValue)
            {
                return Result<BaixaEstoqueDto>.Failure(Errors.InvalidDebitQuantity);
            }

            quantities[item.ProdutoId] = total;
        }

        var normalizedItems = quantities
            .OrderBy(pair => pair.Key)
            .Select(pair => new BaixaEstoqueItem(pair.Key, checked((int)pair.Value)))
            .ToArray();
        var requestHash = ComputeRequestHash(command.OperacaoId, normalizedItems);

        var result = await _repository.DebitBatchAsync(
            command.OperacaoId,
            command.IdempotencyKey!,
            requestHash,
            normalizedItems,
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Result<BaixaEstoqueDto>.Success(Map(result.Value!))
            : Result<BaixaEstoqueDto>.Failure(result.Error);
    }

    private static bool IsValidIdempotencyKey(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaximumIdempotencyKeyLength &&
        !value.Any(char.IsControl);

    private static string ComputeRequestHash(
        Guid operacaoId,
        IReadOnlyList<BaixaEstoqueItem> items)
    {
        var canonical = new StringBuilder("estoque-baixa:v1\n")
            .Append(operacaoId.ToString("D"))
            .Append('\n');

        foreach (var item in items)
        {
            canonical.Append(item.ProdutoId.ToString("D"))
                .Append(':')
                .Append(item.Quantidade.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static BaixaEstoqueDto Map(BaixaEstoqueResultado result) => new(
        result.OperacaoId,
        result.Replayed,
        result.Itens
            .Select(item => new BaixaEstoqueItemDto(item.ProdutoId, item.Saldo, item.Version))
            .ToArray());
}
