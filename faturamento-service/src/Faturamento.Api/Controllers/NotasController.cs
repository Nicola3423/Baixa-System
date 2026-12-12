using System.ComponentModel.DataAnnotations;
using Faturamento.Api.Configuration;
using Faturamento.Api.Contracts;
using Faturamento.Api.Errors;
using Faturamento.Application.DTOs;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Faturamento.Api.Controllers;

[ApiController]
[Authorize]
[Authorize(Policy = GatewayAuthSettings.NomePolitica)]
public sealed class NotasController : ControllerBase
{
    public const string NomeCabecalhoIdempotencia = "Idempotency-Key";
    public const string NomeCabecalhoReplay = "Idempotency-Replayed";

    private readonly IImprimirNotaUseCase _casoUsoImpressao;
    private readonly IImprimirNotaAsyncUseCase _casoUsoImpressaoAsync;
    private readonly NotaUseCases _casosUsoNota;

    public NotasController(
        IImprimirNotaUseCase casoUsoImpressao,
        IImprimirNotaAsyncUseCase casoUsoImpressaoAsync,
        NotaUseCases casosUsoNota)
    {
        _casoUsoImpressao = casoUsoImpressao;
        _casoUsoImpressaoAsync = casoUsoImpressaoAsync;
        _casosUsoNota = casosUsoNota;
    }

    [HttpPost("/api/notas")]
    [ProducesResponseType(typeof(NotaFiscalDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Criar(
        [FromBody] CriarNotaRequest requisicao,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUsoNota.CriarAsync(
            new CriarNotaCommand(requisicao.Itens?.Select(ParaComando).ToArray()),
            HttpContext.TraceIdentifier,
            LerAutorizacao(),
            cancellationToken).ConfigureAwait(false);
        return resultado.EhSucesso
            ? Created($"/api/notas/{resultado.Valor!.Id:D}", resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpGet("/api/notas")]
    [ProducesResponseType(typeof(NotaPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Listar(
        [FromQuery(Name = "cursor")] string? cursor,
        [FromQuery(Name = "limit"), Range(1, NotaUseCases.TamanhoMaximoPagina)] int limite = NotaUseCases.TamanhoPadraoPagina,
        CancellationToken cancellationToken = default)
    {
        var resultado = await _casosUsoNota.ListarAsync(
            new ListarNotasQuery(cursor, limite),
            cancellationToken).ConfigureAwait(false);
        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpGet("/api/notas/{id:guid}")]
    [ProducesResponseType(typeof(NotaFiscalDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var resultado = await _casosUsoNota.ObterPorIdAsync(id, cancellationToken).ConfigureAwait(false);
        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpPut("/api/notas/{id:guid}")]
    [ProducesResponseType(typeof(NotaFiscalDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Atualizar(
        Guid id,
        [FromBody] AtualizarNotaRequest requisicao,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUsoNota.AtualizarAsync(
            new AtualizarNotaCommand(id, requisicao.Itens?.Select(ParaComando).ToArray()),
            HttpContext.TraceIdentifier,
            LerAutorizacao(),
            cancellationToken).ConfigureAwait(false);
        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpDelete("/api/notas/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Excluir(Guid id, CancellationToken cancellationToken)
    {
        var resultado = await _casosUsoNota.ExcluirAsync(id, cancellationToken).ConfigureAwait(false);
        return resultado.EhSucesso
            ? NoContent()
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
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
        if (!Request.Headers.TryGetValue(NomeCabecalhoIdempotencia, out var valoresChave))
        {
            return ApiProblemDetails.DoErro(HttpContext, ErrosDominio.ChaveIdempotenciaObrigatoria);
        }

        if (valoresChave.Count != 1 ||
            string.IsNullOrWhiteSpace(valoresChave[0]) ||
            valoresChave[0]!.Trim().Length > ImprimirNotaUseCase.TamanhoMaximoChaveIdempotencia)
        {
            return ApiProblemDetails.DoErro(HttpContext, ErrosDominio.ChaveIdempotenciaInvalida);
        }

        var resultado = await _casoUsoImpressao.ExecutarAsync(
            id,
            valoresChave[0],
            HttpContext.TraceIdentifier,
            LerAutorizacao(),
            cancellationToken).ConfigureAwait(false);
        if (resultado.EhFalha)
        {
            return ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
        }

        if (resultado.Valor!.Reexecutado)
        {
            Response.Headers[NomeCabecalhoReplay] = "true";
        }

        return Ok(new ImprimirNotaResponse(
            resultado.Valor.Id,
            resultado.Valor.Numero,
            resultado.Valor.Status.ParaValorBanco(),
            resultado.Valor.FechadaEm));
    }

    [HttpPost("/notas/{id:guid}/imprimir-async")]
    [HttpPost("/api/notas/{id:guid}/imprimir-async")]
    [ProducesResponseType(typeof(ImprimirNotaAsyncResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ImprimirAssincrono(Guid id, CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue(NomeCabecalhoIdempotencia, out var valoresChave))
        {
            return ApiProblemDetails.DoErro(HttpContext, ErrosDominio.ChaveIdempotenciaObrigatoria);
        }

        if (valoresChave.Count != 1 ||
            string.IsNullOrWhiteSpace(valoresChave[0]) ||
            valoresChave[0]!.Trim().Length > ImprimirNotaUseCase.TamanhoMaximoChaveIdempotencia)
        {
            return ApiProblemDetails.DoErro(HttpContext, ErrosDominio.ChaveIdempotenciaInvalida);
        }

        var resultado = await _casoUsoImpressaoAsync.ExecutarAsync(
            id,
            valoresChave[0],
            HttpContext.TraceIdentifier,
            cancellationToken).ConfigureAwait(false);
        if (resultado.EhFalha)
        {
            return ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
        }

        if (resultado.Valor!.Reexecutado)
        {
            Response.Headers[NomeCabecalhoReplay] = "true";
        }

        return Accepted(
            $"/api/notas/{resultado.Valor.NotaId:D}",
            new ImprimirNotaAsyncResponse(
                resultado.Valor.NotaId,
                resultado.Valor.OperacaoId,
                resultado.Valor.Numero,
                resultado.Valor.Status,
                resultado.Valor.FechadaEm,
                resultado.Valor.CorrelationId));
    }

    private static NotaItemCommand ParaComando(ItemNotaRequest item) => new(
        item.ProdutoId,
        item.Quantidade);

    private string? LerAutorizacao() => Request.Headers.Authorization.Count == 1
        ? Request.Headers.Authorization[0]
        : null;
}
