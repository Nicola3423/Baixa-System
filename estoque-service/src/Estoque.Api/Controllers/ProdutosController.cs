using System.ComponentModel.DataAnnotations;
using Estoque.Api.Configuration;
using Estoque.Api.Contracts;
using Estoque.Api.Errors;
using Estoque.Application.DTOs;
using Estoque.Application.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Estoque.Api.Controllers;

[ApiController]
[Authorize]
[Authorize(Policy = GatewayAuthSettings.NomePolitica)]
[Route("api/produtos")]
public sealed class ProdutosController : ControllerBase
{
    private readonly ProdutoUseCases _casosUso;

    public ProdutosController(ProdutoUseCases casosUso)
    {
        _casosUso = casosUso;
    }

    [HttpPost]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Criar(
        [FromBody] CriarProdutoRequest requisicao,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUso.CriarAsync(
            new CriarProdutoCommand(requisicao.Codigo, requisicao.Descricao, requisicao.Saldo),
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Created($"/api/produtos/{resultado.Valor!.Id:D}", resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ObterPorId(Guid id, CancellationToken cancellationToken)
    {
        var resultado = await _casosUso.ObterPorIdAsync(id, cancellationToken).ConfigureAwait(false);
        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpGet]
    [ProducesResponseType(typeof(ProdutoPageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Listar(
        [FromQuery(Name = "cursor")] string? cursor,
        [FromQuery(Name = "limit"), Range(1, ProdutoUseCases.TamanhoMaximoPagina)] int limite = ProdutoUseCases.TamanhoPadraoPagina,
        CancellationToken cancellationToken = default)
    {
        var resultado = await _casosUso.ListarAsync(
            new ListarProdutosQuery(cursor, limite),
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Atualizar(
        Guid id,
        [FromBody] AtualizarProdutoRequest requisicao,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUso.AtualizarAsync(
            new AtualizarProdutoCommand(
                id,
                requisicao.Codigo,
                requisicao.Descricao,
                requisicao.VersaoEsperada),
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpPatch("{id:guid}/saldo")]
    [ProducesResponseType(typeof(ProdutoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> AtualizarSaldo(
        Guid id,
        [FromBody] AtualizarSaldoRequest requisicao,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUso.AtualizarSaldoAsync(
            new AtualizarSaldoCommand(id, requisicao.Quantidade, requisicao.VersaoEsperada),
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Ok(resultado.Valor)
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Excluir(
        Guid id,
        [FromQuery(Name = "expectedVersion"), Range(1, long.MaxValue)] long versaoEsperada,
        CancellationToken cancellationToken)
    {
        var resultado = await _casosUso.ExcluirAsync(
            new ExcluirProdutoCommand(id, versaoEsperada),
            cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? NoContent()
            : ApiProblemDetails.DoErro(HttpContext, resultado.Erro);
    }
}
