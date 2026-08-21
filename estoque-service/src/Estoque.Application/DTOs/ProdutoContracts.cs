namespace Estoque.Application.DTOs;

public sealed record CreateProdutoCommand(string? Codigo, string? Descricao, int Saldo);

public sealed record UpdateProdutoCommand(
    Guid Id,
    string? Codigo,
    string? Descricao,
    long ExpectedVersion);

public sealed record UpdateSaldoCommand(Guid Id, int Quantidade, long ExpectedVersion);

public sealed record DeleteProdutoCommand(Guid Id, long ExpectedVersion);

public sealed record ListProdutosQuery(string? Cursor, int Limit = 20);

public sealed record ProdutoDto(
    Guid Id,
    string Codigo,
    string Descricao,
    int Saldo,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ProdutoPageDto(
    IReadOnlyList<ProdutoDto> Items,
    string? NextCursor,
    bool HasMore);

public sealed record ResolveProdutosCommand(IReadOnlyList<Guid>? ProdutoIds);

public sealed record ProdutoSnapshotDto(
    Guid Id,
    string Codigo,
    string Descricao);

public sealed record ResolveProdutosDto(IReadOnlyList<ProdutoSnapshotDto> Items);

public sealed record BaixaEstoqueItemCommand(Guid ProdutoId, int Quantidade);

public sealed record BaixaEstoqueCommand(
    Guid OperacaoId,
    string? IdempotencyKey,
    IReadOnlyList<BaixaEstoqueItemCommand>? Itens);

public sealed record BaixaEstoqueItemDto(Guid ProdutoId, int Saldo, long Version);

public sealed record BaixaEstoqueDto(
    Guid OperacaoId,
    bool Replayed,
    IReadOnlyList<BaixaEstoqueItemDto> Itens);
