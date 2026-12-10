using Estoque.Api.Configuration;
using Estoque.Api.Contracts;
using Estoque.Api.Errors;
using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Estoque.Api.Controllers;

[ApiController]
[Authorize(Policy = ServiceAuthSettings.PoliticaFaturamento)]
[Route("api/internal/produtos")]
public sealed class ProdutosInternosController : ControllerBase
{
    private readonly ProdutoUseCases _casosUso;

    public ProdutosInternosController(ProdutoUseCases casosUso)
    {
        _casosUso = casosUso;
    }

    [HttpPost("resolver")]
    [ProducesResponseType(typeof(ResolverProdutosDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Resolver(
        [FromBody] ResolverProdutosRequest requisicao,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUso.ResolverAtivosAsync(
            new ResolverProdutosCommand(requisicao.ProdutoIds),
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }
}
