namespace Faturamento.Domain.Common;

public static class Errors
{
    public static readonly Error InvalidInvoiceId = new(
        "nota.invalid_id",
        "O identificador da nota fiscal deve ser um UUID válido.",
        ErrorType.Validation);

    public static readonly Error InvalidInvoiceNumber = new(
        "nota.invalid_number",
        "O número da nota fiscal deve ser maior que zero.",
        ErrorType.Validation);

    public static readonly Error InvalidInvoiceStatus = new(
        "nota.invalid_status",
        "O status da nota fiscal é inválido.",
        ErrorType.Validation);

    public static readonly Error InvalidInvoiceDates = new(
        "nota.invalid_dates",
        "As datas da nota fiscal são inconsistentes.",
        ErrorType.Validation);

    public static readonly Error InvoiceNotFound = new(
        "nota.not_found",
        "Nota fiscal não encontrada.",
        ErrorType.NotFound);

    public static readonly Error InvoiceNotOpen = new(
        "nota.not_open",
        "A nota fiscal precisa estar ABERTA para ser impressa.",
        ErrorType.Conflict);

    public static readonly Error InvoiceHasNoItems = new(
        "nota.no_items",
        "Adicione ao menos um item antes de imprimir a nota fiscal.",
        ErrorType.Validation);

    public static readonly Error TooManyInvoiceItems = new(
        "nota.too_many_items",
        "Uma nota fiscal aceita no máximo 100 itens.",
        ErrorType.Validation);

    public static readonly Error DuplicateItemProduct = new(
        "nota.duplicate_product",
        "Cada produto pode aparecer apenas uma vez na nota fiscal.",
        ErrorType.Validation);

    public static readonly Error InvoiceClosedImmutable = new(
        "nota.closed_immutable",
        "Uma nota fiscal FECHADA não pode ser alterada ou excluída.",
        ErrorType.Conflict);

    public static readonly Error InvoicePrintInProgress = new(
        "nota.print_in_progress",
        "A nota fiscal está sendo impressa e não pode ser alterada neste momento.",
        ErrorType.Conflict);

    public static readonly Error InvalidCursor = new(
        "pagination.invalid_cursor",
        "O cursor de paginação é inválido.",
        ErrorType.Validation);

    public static readonly Error ConcurrentInvoiceChange = new(
        "nota.concurrent_change",
        "A nota fiscal foi alterada por outra operação.",
        ErrorType.Conflict);

    public static readonly Error InvalidItemId = new(
        "item.invalid_id",
        "O identificador do item deve ser um UUID válido.",
        ErrorType.Validation);

    public static readonly Error InvalidItemInvoiceId = new(
        "item.invalid_invoice_id",
        "O item deve pertencer a uma nota fiscal válida.",
        ErrorType.Validation);

    public static readonly Error InvalidItemProductId = new(
        "item.invalid_product_id",
        "O item deve referenciar um produto válido.",
        ErrorType.Validation);

    public static readonly Error InvalidItemProductCode = new(
        "item.invalid_product_code",
        "O código do produto é obrigatório e deve possuir no máximo 64 caracteres.",
        ErrorType.Validation);

    public static readonly Error InvalidItemProductDescription = new(
        "item.invalid_product_description",
        "A descrição do produto é obrigatória e deve possuir no máximo 255 caracteres.",
        ErrorType.Validation);

    public static readonly Error InvalidItemQuantity = new(
        "item.invalid_quantity",
        "A quantidade do item deve ser maior que zero.",
        ErrorType.Validation);

    public static readonly Error InvalidItemDates = new(
        "item.invalid_dates",
        "A data de criação do item é inválida.",
        ErrorType.Validation);

    public static readonly Error ItemInvoiceMismatch = new(
        "item.invoice_mismatch",
        "Todos os itens devem pertencer à mesma nota fiscal.",
        ErrorType.Validation);

    public static readonly Error RequiredIdempotencyKey = new(
        "idempotency.key_required",
        "O header Idempotency-Key é obrigatório.",
        ErrorType.Validation);

    public static readonly Error InvalidIdempotencyKey = new(
        "idempotency.invalid_key",
        "O header Idempotency-Key deve possuir entre 1 e 255 caracteres.",
        ErrorType.Validation);

    public static readonly Error IdempotencyConflict = new(
        "idempotency.conflict",
        "A chave de idempotência já foi utilizada para outra requisição.",
        ErrorType.Conflict);

    public static readonly Error IdempotencyInProgress = new(
        "idempotency.in_progress",
        "A impressão desta nota fiscal já está em andamento.",
        ErrorType.Conflict);

    public static readonly Error IdempotencyClaimLost = new(
        "idempotency.claim_lost",
        "A reserva da operação expirou; tente novamente com a mesma chave.",
        ErrorType.Conflict);

    public static readonly Error StockUnavailable = new(
        "estoque.unavailable",
        "O serviço de estoque está temporariamente indisponível. A nota permanece aberta; tente novamente.",
        ErrorType.DependencyUnavailable);

    public static readonly Error StockTimeout = new(
        "estoque.timeout",
        "O serviço de estoque demorou para responder. A nota permanece aberta; tente novamente.",
        ErrorType.DependencyTimeout);

    public static readonly Error InsufficientStock = new(
        "estoque.insufficient_stock",
        "Não há saldo suficiente para todos os itens da nota fiscal.",
        ErrorType.InsufficientStock);

    public static readonly Error StockProductNotFound = new(
        "estoque.product_not_found",
        "Um ou mais produtos não existem ou não estão ativos no estoque.",
        ErrorType.NotFound);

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
