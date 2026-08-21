using System.ComponentModel.DataAnnotations;
using Faturamento.Api.Contracts;
using Faturamento.Api.Configuration;
using Faturamento.Api.Errors;
using Faturamento.Application.DTOs;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using DomainErrors = Faturamento.Domain.Common.Errors;

namespace Faturamento.Api.Controllers;

[ApiController]
[Authorize]
[Authorize(Policy = GatewayAuthSettings.PolicyName)]
public sealed class NotasController : ControllerBase
{
    public const string IdempotencyHeaderName = "Idempotency-Key";
    public const string ReplayHeaderName = "Idempotency-Replayed";

    private readonly IImprimirNotaUseCase _printUseCase;
    private readonly NotaUseCases _notaUseCases;

    public NotasController(IImprimirNotaUseCase printUseCase, NotaUseCases notaUseCases)
    {
        _printUseCase = printUseCase;
        _notaUseCases = notaUseCases;
    }

    [HttpPost("/api/notas")]
    [ProducesResponseType(typeof(NotaFiscalDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create(
        [FromBody] CreateNotaRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _notaUseCases.CreateAsync(
            new CreateNotaCommand(request.Itens?.Select(ToCommand).ToArray()),
            HttpContext.TraceIdentifier,
            ReadAuthorization(),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Created($"/api/notas/{result.Value!.Id:D}", result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpGet("/api/notas")]
    [ProducesResponseType(typeof(NotaPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? cursor,
        [FromQuery, Range(1, NotaUseCases.MaxPageSize)] int limit = NotaUseCases.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var result = await _notaUseCases.ListAsync(
            new ListNotasQuery(cursor, limit),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpGet("/api/notas/{id:guid}")]
    [ProducesResponseType(typeof(NotaFiscalDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await _notaUseCases.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpPut("/api/notas/{id:guid}")]
    [ProducesResponseType(typeof(NotaFiscalDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(
        Guid id,
        [FromBody] UpdateNotaRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _notaUseCases.UpdateAsync(
            new UpdateNotaCommand(id, request.Itens?.Select(ToCommand).ToArray()),
            HttpContext.TraceIdentifier,
            ReadAuthorization(),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpDelete("/api/notas/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await _notaUseCases.DeleteAsync(id, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? NoContent()
            : ApiProblemDetails.FromError(HttpContext, result.Error);
    }

    [HttpPost("/notas/{id:guid}/imprimir")]
    [HttpPost("/api/notas/{id:guid}/imprimir")]
    [ProducesResponseType(typeof(ImprimirNotaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Imprimir(Guid id, CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue(IdempotencyHeaderName, out var keyValues))
        {
            return ApiProblemDetails.FromError(HttpContext, DomainErrors.RequiredIdempotencyKey);
        }

        if (keyValues.Count != 1 ||
            string.IsNullOrWhiteSpace(keyValues[0]) ||
            keyValues[0]!.Trim().Length > ImprimirNotaUseCase.IdempotencyKeyMaxLength)
        {
            return ApiProblemDetails.FromError(HttpContext, DomainErrors.InvalidIdempotencyKey);
        }

        var result = await _printUseCase.ExecuteAsync(
            id,
            keyValues[0],
            HttpContext.TraceIdentifier,
            ReadAuthorization(),
            cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return ApiProblemDetails.FromError(HttpContext, result.Error);
        }

        if (result.Value!.Replayed)
        {
            Response.Headers[ReplayHeaderName] = "true";
        }

        return Ok(new ImprimirNotaResponse(
            result.Value.Id,
            result.Value.Numero,
            result.Value.Status.ToDatabaseValue(),
            result.Value.FechadaAt));
    }

    private static NotaItemCommand ToCommand(NotaItemRequest item) => new(
        item.ProdutoId,
        item.Quantidade);

    private string? ReadAuthorization() => Request.Headers.Authorization.Count == 1
        ? Request.Headers.Authorization[0]
        : null;
}
