using System.ComponentModel.DataAnnotations;
using Faturamento.Api.Configuration;
using Faturamento.Api.Contracts;
using Faturamento.Api.Errors;
using Faturamento.Application.DTOs;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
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

    private readonly IImprimirNotaAsyncUseCase _casoUsoImpressaoAsync;
    private readonly NotaUseCases _casosUsoNota;

    public NotasController(
        IImprimirNotaAsyncUseCase casoUsoImpressaoAsync,
        NotaUseCases casosUsoNota)
    {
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
    [HttpPost("/notas/{id:guid}/imprimir-async")]
    [HttpPost("/api/notas/{id:guid}/imprimir-async")]
    [ProducesResponseType(typeof(ImprimirNotaAsyncResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Imprimir(Guid id, CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue(NomeCabecalhoIdempotencia, out var valoresChave))
        {
            return ApiProblemDetails.DoErro(HttpContext, ErrosDominio.ChaveIdempotenciaObrigatoria);
        }

        if (valoresChave.Count != 1 ||
            string.IsNullOrWhiteSpace(valoresChave[0]) ||
            valoresChave[0]!.Trim().Length > ImprimirNotaAsyncUseCase.TamanhoMaximoChaveIdempotencia)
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
            $"/api/notas/{resultado.Valor.NotaId:D}/impressao",
            new ImprimirNotaAsyncResponse(
                resultado.Valor.NotaId,
                resultado.Valor.OperacaoId,
                resultado.Valor.Numero,
                resultado.Valor.Status,
                resultado.Valor.FechadaEm,
                resultado.Valor.CorrelationId));
    }

    [HttpGet("/notas/{id:guid}/impressao")]
    [HttpGet("/api/notas/{id:guid}/impressao")]
    [ProducesResponseType(typeof(StatusImpressaoNotaResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ObterStatusImpressao(Guid id, CancellationToken cancellationToken)
    {
        var resultado = await _casoUsoImpressaoAsync.ObterStatusAsync(id, cancellationToken)
            .ConfigureAwait(false);
        if (resultado.EhFalha)
        {
            return ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
        }

        var valor = resultado.Valor!;
        return Ok(new StatusImpressaoNotaResponse(
            valor.NotaId,
            valor.Numero,
            valor.StatusNota,
            valor.StatusImpressao,
            valor.FechadaEm,
            valor.ErroCodigo,
            valor.ErroMensagem));
    }

    private static NotaItemCommand ParaComando(ItemNotaRequest item) => new(
        item.ProdutoId,
        item.Quantidade);
}
