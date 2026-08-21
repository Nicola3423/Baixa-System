using System.ComponentModel.DataAnnotations;
using Estoque.Api.Contracts;
using Estoque.Api.Configuration;
using Estoque.Api.Errors;
using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Estoque.Api.Controllers;

[ApiController]
[Authorize]
[Authorize(Policy = GatewayAuthSettings.PolicyName)]
[Route("api/produtos")]
public sealed class ProdutosController : ControllerBase
{
    private readonly ProdutoUseCases _useCases;

    public ProdutosController(ProdutoUseCases useCases)
    {
        _useCases = useCases;
    }

    [HttpPost]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateProdutoRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _useCases.CreateAsync(
            new CreateProdutoCommand(request.Codigo, request.Descricao, request.Saldo),
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Created($"/api/produtos/{result.Value!.Id:D}", result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await _useCases.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpGet]
    [ProducesResponseType(typeof(ProdutoPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? cursor,
        [FromQuery, Range(1, ProdutoUseCases.MaxPageSize)] int limit = ProdutoUseCases.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await _useCases.ListAsync(
            new ListProdutosQuery(cursor, limit),
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateProdutoRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _useCases.UpdateAsync(
            new UpdateProdutoCommand(
                id,
                request.Codigo,
                request.Descricao,
                request.ExpectedVersion),
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpPatch("{id:guid}/saldo")]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> UpdateSaldo(
        Guid id,
        [FromBody] UpdateSaldoRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _useCases.UpdateSaldoAsync(
            new UpdateSaldoCommand(id, request.Quantidade, request.ExpectedVersion),
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(
        Guid id,
        [FromQuery, Range(1, long.MaxValue)] long expectedVersion,
        CancellationToken cancellationToken)
    {
        var result = await _useCases.DeleteAsync(
            new DeleteProdutoCommand(id, expectedVersion),
            cancellationToken).ConfigureAwait(false);

        return result.IsSuccess
            ? NoContent()
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }
}
