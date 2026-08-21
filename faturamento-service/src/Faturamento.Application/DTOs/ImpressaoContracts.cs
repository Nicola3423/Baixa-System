using Faturamento.Domain.Enums;

namespace Faturamento.Application.DTOs;

public sealed record ImprimirNotaResult(
    Guid Id,
    long Numero,
    StatusNF Status,
    DateTimeOffset? FechadaAt,
    bool Replayed);

public sealed record BaixaEstoqueItem(Guid ProdutoId, int Quantidade);

public sealed record BaixaEstoqueRequest(
    Guid NotaFiscalId,
    string IdempotencyKey,
    IReadOnlyList<BaixaEstoqueItem> Itens);
