using Estoque.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Estoque.Api.Errors;

public static class ApiProblemDetails
{
    public static IActionResult FromError(HttpContext httpContext, Error error)
    {
        if (error.Type == ErrorType.Cancelled && httpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }

        var status = GetStatus(error.Type);
        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            httpContext.Response.Headers.RetryAfter = "5";
        }

        return CreateObjectResult(Create(httpContext, status, GetTitle(error.Type), error.Message, error.Code));
    }

    public static IActionResult FromModelState(HttpContext httpContext, ModelStateDictionary modelState)
    {
        var problem = new ValidationProblemDetails(modelState)
        {
            Type = "urn:problem:estoque:request:validation",
            Title = "Requisição inválida",
            Status = StatusCodes.Status400BadRequest,
            Detail = "Um ou mais campos não passaram pela validação.",
            Instance = httpContext.Request.Path,
        };
        AddExtensions(problem, httpContext, "request.validation");

        return CreateObjectResult(problem);
    }

    public static Task WriteAsync(
        HttpContext httpContext,
        int status,
        string title,
        string detail,
        string errorCode)
    {
        if (httpContext.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        var problem = Create(httpContext, status, title, detail, errorCode);
        return httpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken: httpContext.RequestAborted);
    }

    private static ProblemDetails Create(
        HttpContext httpContext,
        int status,
        string title,
        string detail,
        string errorCode)
    {
        var problem = new ProblemDetails
        {
            Type = $"urn:problem:estoque:{errorCode.Replace('.', ':')}",
            Title = title,
            Status = status,
            Detail = detail,
            Instance = httpContext.Request.Path,
        };
        AddExtensions(problem, httpContext, errorCode);
        return problem;
    }

    private static ObjectResult CreateObjectResult(ProblemDetails problem)
    {
        var result = new ObjectResult(problem)
        {
            StatusCode = problem.Status,
        };
        result.ContentTypes.Add("application/problem+json");
        return result;
    }

    private static void AddExtensions(
        ProblemDetails problem,
        HttpContext httpContext,
        string errorCode)
    {
        problem.Extensions["errorCode"] = errorCode;
        problem.Extensions["correlationId"] = httpContext.TraceIdentifier;
    }

    private static int GetStatus(ErrorType type) => type switch
    {
        ErrorType.Validation => StatusCodes.Status400BadRequest,
        ErrorType.NotFound => StatusCodes.Status404NotFound,
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.InsufficientStock => StatusCodes.Status422UnprocessableEntity,
        ErrorType.DependencyUnavailable or ErrorType.DependencyTimeout =>
            StatusCodes.Status503ServiceUnavailable,
        ErrorType.Cancelled => StatusCodes.Status408RequestTimeout,
        _ => StatusCodes.Status500InternalServerError,
    };

    private static string GetTitle(ErrorType type) => type switch
    {
        ErrorType.Validation => "Requisição inválida",
        ErrorType.NotFound => "Recurso não encontrado",
        ErrorType.Conflict => "Conflito de concorrência",
        ErrorType.InsufficientStock => "Saldo insuficiente",
        ErrorType.DependencyUnavailable => "Dependência indisponível",
        ErrorType.DependencyTimeout => "Tempo limite excedido",
        ErrorType.Cancelled => "Requisição cancelada",
        _ => "Erro interno",
    };
}

