using Faturamento.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Faturamento.Api.Errors;

public static class ApiProblemDetails
{
    public static IActionResult FromError(HttpContext httpContext, Error error)
    {
        if (error.Type == ErrorType.Cancelled && httpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }

        var status = GetStatus(error.Type);
        int? retryAfterSeconds = status == StatusCodes.Status503ServiceUnavailable ? 5 : null;
        return CreateResult(
            httpContext,
            status,
            GetTitle(error.Type),
            error.Message,
            error.Code,
            retryAfterSeconds);
    }

    public static IActionResult CreateResult(
        HttpContext httpContext,
        int status,
        string title,
        string detail,
        string errorCode,
        int? retryAfterSeconds = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        SetRetryAfter(httpContext, retryAfterSeconds);
        var problem = Create(httpContext, status, title, detail, errorCode, extensions);
        return CreateObjectResult(problem);
    }

    public static IActionResult FromModelState(
        HttpContext httpContext,
        ModelStateDictionary modelState)
    {
        var problem = new ValidationProblemDetails(modelState)
        {
            Type = "urn:problem:faturamento:request:validation",
            Title = "Requisição inválida",
            Status = StatusCodes.Status400BadRequest,
            Detail = "Um ou mais campos não passaram pela validação.",
            Instance = httpContext.Request.Path,
        };
        AddStandardExtensions(problem, httpContext, "request.validation");

        return CreateObjectResult(problem);
    }

    public static Task WriteAsync(
        HttpContext httpContext,
        int status,
        string title,
        string detail,
        string errorCode,
        int? retryAfterSeconds = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        if (httpContext.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        SetRetryAfter(httpContext, retryAfterSeconds);
        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        var problem = Create(httpContext, status, title, detail, errorCode, extensions);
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
        string errorCode,
        IReadOnlyDictionary<string, object?>? extensions)
    {
        var problem = new ProblemDetails
        {
            Type = $"urn:problem:faturamento:{errorCode.Replace('.', ':')}",
            Title = title,
            Status = status,
            Detail = detail,
            Instance = httpContext.Request.Path,
        };
        AddStandardExtensions(problem, httpContext, errorCode);

        if (extensions is not null)
        {
            foreach (var (key, value) in extensions)
            {
                problem.Extensions[key] = value;
            }
        }

        return problem;
    }

    private static void AddStandardExtensions(
        ProblemDetails problem,
        HttpContext httpContext,
        string errorCode)
    {
        problem.Extensions["errorCode"] = errorCode;
        problem.Extensions["correlationId"] = httpContext.TraceIdentifier;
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

    private static void SetRetryAfter(HttpContext httpContext, int? retryAfterSeconds)
    {
        if (retryAfterSeconds.HasValue)
        {
            httpContext.Response.Headers.RetryAfter = retryAfterSeconds.Value.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        }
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
        ErrorType.Conflict => "Conflito na operação",
        ErrorType.InsufficientStock => "Saldo insuficiente",
        ErrorType.DependencyUnavailable => "Dependência indisponível",
        ErrorType.DependencyTimeout => "Tempo limite excedido",
        ErrorType.Cancelled => "Requisição cancelada",
        _ => "Erro interno",
    };
}
