using Estoque.Domain.Common;
using Estoque.Domain.ValueObjects;

namespace Estoque.Domain.Entities;

public sealed class Produto
{
    private Produto(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        int saldo,
        long version,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt)
    {
        Id = id;
        Codigo = codigo;
        Descricao = descricao;
        Saldo = saldo;
        Version = version;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        DeletedAt = deletedAt;
    }

    public Guid Id { get; }

    public ProdutoCodigo Codigo { get; }

    public ProdutoDescricao Descricao { get; }

    public int Saldo { get; }

    public long Version { get; }

    public DateTimeOffset CreatedAt { get; }

    public DateTimeOffset UpdatedAt { get; }

    public DateTimeOffset? DeletedAt { get; }

    public static Result<Produto> Create(
        string? codigo,
        string? descricao,
        int saldo,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        var codigoResult = ProdutoCodigo.Create(codigo);
        if (codigoResult.IsFailure)
        {
            return Result<Produto>.Failure(codigoResult.Error);
        }

        var descricaoResult = ProdutoDescricao.Create(descricao);
        if (descricaoResult.IsFailure)
        {
            return Result<Produto>.Failure(descricaoResult.Error);
        }

        if (saldo < 0)
        {
            return Result<Produto>.Failure(Errors.InvalidStock);
        }

        var now = timeProvider.GetUtcNow();
        return Result<Produto>.Success(new Produto(
            Guid.NewGuid(),
            codigoResult.Value!,
            descricaoResult.Value!,
            saldo,
            1,
            now,
            now,
            null));
    }

    public static Result<Produto> Restore(
        Guid id,
        string? codigo,
        string? descricao,
        int saldo,
        long version,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        DateTimeOffset? deletedAt)
    {
        if (id == Guid.Empty)
        {
            return Result<Produto>.Failure(Errors.InvalidProductId);
        }

        var codigoResult = ProdutoCodigo.Create(codigo);
        if (codigoResult.IsFailure)
        {
            return Result<Produto>.Failure(codigoResult.Error);
        }

        var descricaoResult = ProdutoDescricao.Create(descricao);
        if (descricaoResult.IsFailure)
        {
            return Result<Produto>.Failure(descricaoResult.Error);
        }

        if (saldo < 0)
        {
            return Result<Produto>.Failure(Errors.InvalidStock);
        }

        if (version <= 0)
        {
            return Result<Produto>.Failure(Errors.InvalidVersion);
        }

        if (deletedAt.HasValue && deletedAt.Value < createdAt)
        {
            return Result<Produto>.Failure(Errors.InvalidDeletionDate);
        }

        return Result<Produto>.Success(new Produto(
            id,
            codigoResult.Value!,
            descricaoResult.Value!,
            saldo,
            version,
            createdAt,
            updatedAt,
            deletedAt));
    }
}

