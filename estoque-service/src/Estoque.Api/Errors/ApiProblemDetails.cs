using Estoque.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Estoque.Api.Errors;

public static class ApiProblemDetails
{
    public static IActionResult DoErro(HttpContext httpContext, Erro erro)
    {
        if (erro.Tipo == TipoErro.Cancelado && httpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }

        var status = ObterStatus(erro.Tipo);
        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            httpContext.Response.Headers.RetryAfter = "5";
        }

        return CriarObjectResult(Criar(httpContext, status, ObterTitulo(erro.Tipo), erro.Mensagem, erro.Codigo));
    }

    public static IActionResult DoModelState(HttpContext httpContext, ModelStateDictionary modelState)
    {
        var problema = new ValidationProblemDetails(modelState)
        {
            Type = "urn:problem:estoque:request:validation",
            Title = "Requisição inválida",
            Status = StatusCodes.Status400BadRequest,
            Detail = "Um ou mais campos não passaram pela validação.",
            Instance = httpContext.Request.Path,
        };
        AdicionarExtensoes(problema, httpContext, "request.validation");

        return CriarObjectResult(problema);
    }

    public static Task EscreverAsync(
        HttpContext httpContext,
        int status,
        string titulo,
        string detalhe,
        string codigoErro)
    {
        if (httpContext.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        var problema = Criar(httpContext, status, titulo, detalhe, codigoErro);
        return httpContext.Response.WriteAsJsonAsync(
            problema,
            options: null,
            contentType: "application/problem+json",
            cancellationToken: httpContext.RequestAborted);
    }

    private static ProblemDetails Criar(
        HttpContext httpContext,
        int status,
        string titulo,
        string detalhe,
        string codigoErro)
    {
        var problema = new ProblemDetails
        {
            Type = $"urn:problem:estoque:{codigoErro.Replace('.', ':')}",
            Title = titulo,
            Status = status,
            Detail = detalhe,
            Instance = httpContext.Request.Path,
        };
        AdicionarExtensoes(problema, httpContext, codigoErro);
        return problema;
    }

    private static ObjectResult CriarObjectResult(ProblemDetails problema)
    {
        var resultado = new ObjectResult(problema)
        {
            StatusCode = problema.Status,
        };
        resultado.ContentTypes.Add("application/problem+json");
        return resultado;
    }

    private static void AdicionarExtensoes(
        ProblemDetails problema,
        HttpContext httpContext,
        string codigoErro)
    {
        problema.Extensions["errorCode"] = codigoErro;
        problema.Extensions["correlationId"] = httpContext.TraceIdentifier;
    }

    private static int ObterStatus(TipoErro tipo) => tipo switch
    {
        TipoErro.Validacao => StatusCodes.Status400BadRequest,
        TipoErro.NaoEncontrado => StatusCodes.Status404NotFound,
        TipoErro.Conflito => StatusCodes.Status409Conflict,
        TipoErro.SaldoInsuficiente => StatusCodes.Status422UnprocessableEntity,
        TipoErro.DependenciaIndisponivel or TipoErro.TempoLimiteDependencia =>
            StatusCodes.Status503ServiceUnavailable,
        TipoErro.Cancelado => StatusCodes.Status408RequestTimeout,
        _ => StatusCodes.Status500InternalServerError,
    };

    private static string ObterTitulo(TipoErro tipo) => tipo switch
    {
        TipoErro.Validacao => "Requisição inválida",
        TipoErro.NaoEncontrado => "Recurso não encontrado",
        TipoErro.Conflito => "Conflito de concorrência",
        TipoErro.SaldoInsuficiente => "Saldo insuficiente",
        TipoErro.DependenciaIndisponivel => "Dependência indisponível",
        TipoErro.TempoLimiteDependencia => "Tempo limite excedido",
        TipoErro.Cancelado => "Requisição cancelada",
        _ => "Erro interno",
    };
}
