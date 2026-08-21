using Estoque.Api.Configuration;
using Estoque.Api.Contracts;
using Estoque.Api.Errors;
using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Estoque.Api.Controllers;

[ApiController]
[Authorize(Policy = ServiceAuthSettings.BillingPolicy)]
[Route("api/internal/produtos")]
public sealed class ProdutosInternosController : ControllerBase
{
    private readonly ProdutoUseCases _useCases;

    public ProdutosInternosController(ProdutoUseCases useCases)
    {
        _useCases = useCases;
    }

    [HttpPost("resolver")]
    [ProducesResponseType(typeof(ResolveProdutosDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Resolve(
        [FromBody] ResolveProdutosRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _useCases.ResolveActiveAsync(
            new ResolveProdutosCommand(request.ProdutoIds),
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }
}
