using Estoque.Api.Contracts;
using Estoque.Api.Configuration;
using Estoque.Api.Errors;
using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Estoque.Domain.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using DomainErrors = Estoque.Domain.Common.Errors;

namespace Estoque.Api.Controllers;

[ApiController]
[Authorize(Policy = ServiceAuthSettings.BillingPolicy)]
[Route("api/internal/estoque/baixas")]
public sealed class EstoqueInternoController : ControllerBase
{
    public const string IdempotencyHeaderName = "Idempotency-Key";

    private readonly BaixaEstoqueUseCases _useCases;

    public EstoqueInternoController(BaixaEstoqueUseCases useCases)
    {
        _useCases = useCases;
    }

    [HttpPost]
    [ProducesResponseType(typeof(BaixaEstoqueDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> DebitBatch(
        [FromBody] BaixaEstoqueRequest request,
        CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue(IdempotencyHeaderName, out var values) ||
            values.Count != 1 ||
            string.IsNullOrWhiteSpace(values[0]))
        {
            return ApiProblemDetails.FromError(HttpContext, DomainErrors.InvalidIdempotencyKey);
        }

        var command = new BaixaEstoqueCommand(
            request.OperacaoId,
            values[0],
            request.Itens?
                .Select(item => new BaixaEstoqueItemCommand(item.ProdutoId, item.Quantidade))
                .ToArray());
        var result = await _useCases.ExecuteAsync(command, cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }
}
