namespace Faturamento.Application.DTOs;

#region Commands & Queries (Entrada da Camada de Aplicação)

public sealed record NotaItemCommand(
    Guid ProdutoId,
    int Quantidade);

public sealed record CreateNotaCommand(
    IReadOnlyList<NotaItemCommand>? Itens);

public sealed record UpdateNotaCommand(
    Guid Id,
    IReadOnlyList<NotaItemCommand>? Itens);

public sealed record ListNotasQuery(
    string? Cursor,
    int Limit = 50);

#endregion

#region DTOs (Saída da Camada de Aplicação)

public sealed record ItemNotaDto(
    Guid Id,
    Guid ProdutoId,
    string ProdutoCodigo,
    string ProdutoDescricao,
    int Quantidade);

public sealed record NotaFiscalDto(
    Guid Id,
    long Numero,
    string Status,
    IReadOnlyList<ItemNotaDto> Itens,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? FechadaAt);

public sealed record NotaPageDto(
    IReadOnlyList<NotaFiscalDto> Items,
    string? NextCursor,
    bool HasMore);

#endregion
