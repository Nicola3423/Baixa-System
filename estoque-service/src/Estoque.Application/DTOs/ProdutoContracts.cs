using System.Text.Json.Serialization;

namespace Estoque.Application.DTOs;

public sealed record CriarProdutoCommand(string? Codigo, string? Descricao, int Saldo);

public sealed record AtualizarProdutoCommand(
    Guid Id,
    string? Codigo,
    string? Descricao,
    long VersaoEsperada);

public sealed record AtualizarSaldoCommand(Guid Id, int Quantidade, long VersaoEsperada);

public sealed record ExcluirProdutoCommand(Guid Id, long VersaoEsperada);

public sealed record ListarProdutosQuery(string? Cursor, int Limite = 20);

public sealed record ProdutoDto(
    Guid Id,
    string Codigo,
    string Descricao,
    int Saldo,
    [property: JsonPropertyName("version")] long Versao,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CriadoEm,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset AtualizadoEm);

public sealed record ProdutoPageDto(
    [property: JsonPropertyName("items")] IReadOnlyList<ProdutoDto> Itens,
    [property: JsonPropertyName("nextCursor")] string? ProximoCursor,
    [property: JsonPropertyName("hasMore")] bool PossuiMais);

public sealed record ResolverProdutosCommand(IReadOnlyList<Guid>? ProdutoIds);

public sealed record ProdutoSnapshotDto(
    Guid Id,
    string Codigo,
    string Descricao);

public sealed record ResolverProdutosDto(
    [property: JsonPropertyName("items")] IReadOnlyList<ProdutoSnapshotDto> Itens);

public sealed record BaixaEstoqueItemCommand(Guid ProdutoId, int Quantidade);

public sealed record BaixaEstoqueCommand(
    Guid OperacaoId,
    string? ChaveIdempotencia,
    IReadOnlyList<BaixaEstoqueItemCommand>? Itens);

public sealed record BaixaEstoqueItemDto(
    Guid ProdutoId,
    int Saldo,
    [property: JsonPropertyName("version")] long Versao);

public sealed record BaixaEstoqueDto(
    Guid OperacaoId,
    [property: JsonPropertyName("replayed")] bool Reexecutado,
    IReadOnlyList<BaixaEstoqueItemDto> Itens);
