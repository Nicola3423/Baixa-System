namespace Estoque.Domain.Common;

public static class Errors
{
    public static readonly Error InvalidProductId = new(
        "produto.invalid_id",
        "O identificador do produto deve ser um UUID válido.",
        ErrorType.Validation);

    public static readonly Error InvalidProductCode = new(
        "produto.invalid_code",
        "O código do produto é obrigatório e deve possuir no máximo 64 caracteres.",
        ErrorType.Validation);

    public static readonly Error InvalidProductDescription = new(
        "produto.invalid_description",
        "A descrição do produto é obrigatória e deve possuir no máximo 255 caracteres.",
        ErrorType.Validation);

    public static readonly Error InvalidStock = new(
        "produto.invalid_stock",
        "O saldo do produto não pode ser negativo.",
        ErrorType.Validation);

    public static readonly Error InvalidVersion = new(
        "produto.invalid_version",
        "A versão esperada deve ser maior que zero.",
        ErrorType.Validation);

    public static readonly Error InvalidDebitQuantity = new(
        "produto.invalid_debit_quantity",
        "A quantidade da baixa deve ser maior que zero.",
        ErrorType.Validation);

    public static readonly Error InvalidOperationId = new(
        "estoque.baixa.invalid_operation_id",
        "O identificador da operação deve ser um UUID válido.",
        ErrorType.Validation);

    public static readonly Error EmptyDebitItems = new(
        "estoque.baixa.empty_items",
        "A baixa deve possuir ao menos um item.",
        ErrorType.Validation);

    public static readonly Error InvalidIdempotencyKey = new(
        "idempotency.invalid_key",
        "O header Idempotency-Key é obrigatório e deve possuir no máximo 255 caracteres.",
        ErrorType.Validation);

    public static readonly Error IdempotencyConflict = new(
        "idempotency.payload_conflict",
        "A Idempotency-Key informada já foi utilizada com outra requisição.",
        ErrorType.Conflict);

    public static readonly Error IdempotencyInProgress = new(
        "idempotency.in_progress",
        "Uma requisição com esta Idempotency-Key ainda está em processamento.",
        ErrorType.Conflict);

    public static readonly Error InvalidDeletionDate = new(
        "produto.invalid_deletion_date",
        "A data de exclusão não pode ser anterior à criação do produto.",
        ErrorType.Validation);

    public static readonly Error ProductNotFound = new(
        "produto.not_found",
        "Produto não encontrado.",
        ErrorType.NotFound);

    public static readonly Error EmptyProductLookup = new(
        "produto.lookup.empty",
        "Informe ao menos um produto para consulta.",
        ErrorType.Validation);

    public static readonly Error TooManyProductsInLookup = new(
        "produto.lookup.too_many",
        "A consulta aceita no máximo 100 produtos.",
        ErrorType.Validation);

    public static readonly Error DuplicateProductInLookup = new(
        "produto.lookup.duplicate",
        "Cada produto pode aparecer apenas uma vez na consulta.",
        ErrorType.Validation);

    public static readonly Error ProductLookupIncomplete = new(
        "produto.lookup.not_found",
        "Um ou mais produtos não existem ou foram excluídos.",
        ErrorType.NotFound);

    public static readonly Error DuplicateProductCode = new(
        "produto.duplicate_code",
        "Já existe um produto ativo com o código informado.",
        ErrorType.Conflict);

    public static readonly Error VersionConflict = new(
        "produto.version_conflict",
        "O produto foi alterado por outra operação. Recarregue os dados e tente novamente.",
        ErrorType.Conflict);

    public static readonly Error ConcurrentChange = new(
        "produto.concurrent_change",
        "O produto foi alterado simultaneamente. Tente novamente.",
        ErrorType.Conflict);

    public static readonly Error InsufficientStock = new(
        "produto.insufficient_stock",
        "Saldo insuficiente para realizar a baixa.",
        ErrorType.InsufficientStock);

    public static readonly Error InvalidCursor = new(
        "pagination.invalid_cursor",
        "O cursor de paginação é inválido.",
        ErrorType.Validation);

    public static readonly Error InvalidPageSize = new(
        "pagination.invalid_limit",
        "O limite deve estar entre 1 e 100.",
        ErrorType.Validation);

    public static readonly Error DatabaseUnavailable = new(
        "database.unavailable",
        "O banco de dados está temporariamente indisponível.",
        ErrorType.DependencyUnavailable);

    public static readonly Error DatabaseTimeout = new(
        "database.timeout",
        "A operação no banco de dados excedeu o tempo limite.",
        ErrorType.DependencyTimeout);

    public static readonly Error RequestCancelled = new(
        "request.cancelled",
        "A operação foi cancelada pelo cliente.",
        ErrorType.Cancelled);

    public static readonly Error PersistenceInvariantViolation = new(
        "database.invalid_data",
        "O banco de dados retornou dados incompatíveis com o domínio.",
        ErrorType.Unexpected);
}
