using System.ComponentModel.DataAnnotations;
using Faturamento.Application.UseCases;

namespace Faturamento.Api.Contracts;

public sealed record ItemNotaRequest(
    Guid ProdutoId,
    [param: Range(1, int.MaxValue)] int Quantidade);

public sealed record CriarNotaRequest(
    [param: Required, MinLength(1), MaxLength(NotaUseCases.MaximoItens)]
    IReadOnlyList<ItemNotaRequest>? Itens);

public sealed record AtualizarNotaRequest(
    [param: Required, MinLength(1), MaxLength(NotaUseCases.MaximoItens)]
    IReadOnlyList<ItemNotaRequest>? Itens);
