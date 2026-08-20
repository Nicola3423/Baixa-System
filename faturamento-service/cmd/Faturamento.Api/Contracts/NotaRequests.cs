using System.ComponentModel.DataAnnotations;
using Faturamento.Application.UseCases;

namespace Faturamento.Api.Contracts;

public sealed record NotaItemRequest(
    Guid ProdutoId,
    [param: Range(1, int.MaxValue)] int Quantidade);

public sealed record CreateNotaRequest(
    [param: Required, MinLength(1), MaxLength(NotaUseCases.MaxItems)]
    IReadOnlyList<NotaItemRequest>? Itens);

public sealed record UpdateNotaRequest(
    [param: Required, MinLength(1), MaxLength(NotaUseCases.MaxItems)]
    IReadOnlyList<NotaItemRequest>? Itens);
