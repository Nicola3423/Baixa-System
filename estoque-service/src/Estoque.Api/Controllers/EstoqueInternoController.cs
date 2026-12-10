using Estoque.Api.Configuration;
using Estoque.Api.Contracts;
using Estoque.Api.Errors;
using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Estoque.Domain.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Estoque.Api.Controllers;

[ApiController]
[Authorize(Policy = ServiceAuthSettings.PoliticaFaturamento)]
[Route("api/internal/estoque/baixas")]
public sealed class EstoqueInternoController : ControllerBase
{
    public const string NomeCabecalhoIdempotencia = "Idempotency-Key";

    private readonly BaixaEstoqueUseCases _casosUso;

    public EstoqueInternoController(BaixaEstoqueUseCases casosUso)
    {
        _casosUso = casosUso;
    }

    [HttpPost]
    [ProducesResponseType(typeof(BaixaEstoqueDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> BaixarEmLote(
        [FromBody] BaixaEstoqueRequest requisicao,
        CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue(NomeCabecalhoIdempotencia, out var valores) ||
            valores.Count != 1 ||
            string.IsNullOrWhiteSpace(valores[0]))
        {
            return ApiProblemDetails.DoErro(HttpContext, ErrosDominio.ChaveIdempotenciaInvalida);
        }

        var comando = new BaixaEstoqueCommand(
            requisicao.OperacaoId,
            valores[0],
            requisicao.Itens?
                .Select(item => new BaixaEstoqueItemCommand(item.ProdutoId, item.Quantidade))
                .ToArray());
        var resultado = await _casosUso.ExecutarAsync(comando, cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }
}
