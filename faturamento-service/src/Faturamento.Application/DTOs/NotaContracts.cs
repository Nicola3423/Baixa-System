using System.Text.Json.Serialization;

namespace Faturamento.Application.DTOs;

#region Comandos e Consultas (Entrada da Camada de Aplicação)

public sealed record NotaItemCommand(
    Guid ProdutoId,
    int Quantidade);

public sealed record CriarNotaCommand(
    IReadOnlyList<NotaItemCommand>? Itens);

public sealed record AtualizarNotaCommand(
    Guid Id,
    IReadOnlyList<NotaItemCommand>? Itens);

public sealed record ListarNotasQuery(
    string? Cursor,
    int Limite = 50);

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
    [property: JsonPropertyName("createdAt")] DateTimeOffset CriadoEm,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset AtualizadoEm,
    [property: JsonPropertyName("fechadaAt")] DateTimeOffset? FechadaEm);

public sealed record NotaPageDto(
    [property: JsonPropertyName("items")] IReadOnlyList<NotaFiscalDto> Itens,
    [property: JsonPropertyName("nextCursor")] string? ProximoCursor,
    [property: JsonPropertyName("hasMore")] bool TemMais);

#endregion
