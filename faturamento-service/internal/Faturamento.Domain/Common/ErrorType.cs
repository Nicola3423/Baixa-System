namespace Faturamento.Domain.Common;

public enum ErrorType
{
    None = 0,
    Validation,
    NotFound,
    Conflict,
    InsufficientStock,
    DependencyUnavailable,
    DependencyTimeout,
    Cancelled,
    Unexpected,
}
