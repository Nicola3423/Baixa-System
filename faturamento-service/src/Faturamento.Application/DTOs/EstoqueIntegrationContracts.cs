namespace Faturamento.Application.DTOs;

/// <summary>
/// Contratos de integração utilizados na comunicação com o microsserviço de Estoque.
/// </summary>
public sealed record ProdutoSnapshot(
    Guid Id,
    string Codigo,
    string Descricao);

public sealed record BaixaEstoqueItem(
    Guid ProdutoId,
    int Quantidade);

public sealed record BaixaEstoqueRequest(
    Guid NotaFiscalId,
    string ChaveIdempotencia,
    IReadOnlyList<BaixaEstoqueItem> Itens);
