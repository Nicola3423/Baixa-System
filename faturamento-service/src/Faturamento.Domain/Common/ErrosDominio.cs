namespace Faturamento.Domain.Common;

public static class ErrosDominio
{
    public static readonly Erro IdNotaInvalido = new(
        "nota.invalid_id",
        "O identificador da nota fiscal deve ser um UUID válido.",
        TipoErro.Validacao);

    public static readonly Erro NumeroNotaInvalido = new(
        "nota.invalid_number",
        "O número da nota fiscal deve ser maior que zero.",
        TipoErro.Validacao);

    public static readonly Erro StatusNotaInvalido = new(
        "nota.invalid_status",
        "O status da nota fiscal é inválido.",
        TipoErro.Validacao);

    public static readonly Erro DatasNotaInvalidas = new(
        "nota.invalid_dates",
        "As datas da nota fiscal são inconsistentes.",
        TipoErro.Validacao);

    public static readonly Erro NotaNaoEncontrada = new(
        "nota.not_found",
        "Nota fiscal não encontrada.",
        TipoErro.NaoEncontrado);

    public static readonly Erro NotaNaoAberta = new(
        "nota.not_open",
        "A nota fiscal precisa estar ABERTA para ser impressa.",
        TipoErro.Conflito);

    public static readonly Erro NotaSemItens = new(
        "nota.no_items",
        "Adicione ao menos um item antes de imprimir a nota fiscal.",
        TipoErro.Validacao);

    public static readonly Erro LimiteItensNotaExcedido = new(
        "nota.too_many_items",
        "Uma nota fiscal aceita no máximo 100 itens.",
        TipoErro.Validacao);

    public static readonly Erro ProdutoDuplicadoNaNota = new(
        "nota.duplicate_product",
        "Cada produto pode aparecer apenas uma vez na nota fiscal.",
        TipoErro.Validacao);

    public static readonly Erro NotaFechadaImutavel = new(
        "nota.closed_immutable",
        "Uma nota fiscal FECHADA não pode ser alterada ou excluída.",
        TipoErro.Conflito);

    public static readonly Erro ImpressaoNotaEmAndamento = new(
        "nota.print_in_progress",
        "A nota fiscal está sendo impressa e não pode ser alterada neste momento.",
        TipoErro.Conflito);

    public static readonly Erro CursorInvalido = new(
        "pagination.invalid_cursor",
        "O cursor de paginação é inválido.",
        TipoErro.Validacao);

    public static readonly Erro AlteracaoConcorrenteNota = new(
        "nota.concurrent_change",
        "A nota fiscal foi alterada por outra operação.",
        TipoErro.Conflito);

    public static readonly Erro IdItemInvalido = new(
        "item.invalid_id",
        "O identificador do item deve ser um UUID válido.",
        TipoErro.Validacao);

    public static readonly Erro IdNotaItemInvalido = new(
        "item.invalid_invoice_id",
        "O item deve pertencer a uma nota fiscal válida.",
        TipoErro.Validacao);

    public static readonly Erro IdProdutoItemInvalido = new(
        "item.invalid_product_id",
        "O item deve referenciar um produto válido.",
        TipoErro.Validacao);

    public static readonly Erro CodigoProdutoItemInvalido = new(
        "item.invalid_product_code",
        "O código do produto é obrigatório e deve possuir no máximo 64 caracteres.",
        TipoErro.Validacao);

    public static readonly Erro DescricaoProdutoItemInvalida = new(
        "item.invalid_product_description",
        "A descrição do produto é obrigatória e deve possuir no máximo 255 caracteres.",
        TipoErro.Validacao);

    public static readonly Erro QuantidadeItemInvalida = new(
        "item.invalid_quantity",
        "A quantidade do item deve ser maior que zero.",
        TipoErro.Validacao);

    public static readonly Erro DatasItemInvalidas = new(
        "item.invalid_dates",
        "A data de criação do item é inválida.",
        TipoErro.Validacao);

    public static readonly Erro ItemOutraNota = new(
        "item.invoice_mismatch",
        "Todos os itens devem pertencer à mesma nota fiscal.",
        TipoErro.Validacao);

    public static readonly Erro ChaveIdempotenciaObrigatoria = new(
        "idempotency.key_required",
        "O header Idempotency-Key é obrigatório.",
        TipoErro.Validacao);

    public static readonly Erro ChaveIdempotenciaInvalida = new(
        "idempotency.invalid_key",
        "O header Idempotency-Key deve possuir entre 1 e 255 caracteres.",
        TipoErro.Validacao);

    public static readonly Erro ConflitoIdempotencia = new(
        "idempotency.conflict",
        "A chave de idempotência já foi utilizada para outra requisição.",
        TipoErro.Conflito);

    public static readonly Erro IdempotenciaEmAndamento = new(
        "idempotency.in_progress",
        "A impressão desta nota fiscal já está em andamento.",
        TipoErro.Conflito);

    public static readonly Erro ReservaIdempotenciaPerdida = new(
        "idempotency.claim_lost",
        "A reserva da operação expirou; tente novamente com a mesma chave.",
        TipoErro.Conflito);

    public static readonly Erro EstoqueIndisponivel = new(
        "estoque.unavailable",
        "O serviço de estoque está temporariamente indisponível. A nota permanece aberta; tente novamente.",
        TipoErro.DependenciaIndisponivel);

    public static readonly Erro TempoLimiteEstoque = new(
        "estoque.timeout",
        "O serviço de estoque demorou para responder. A nota permanece aberta; tente novamente.",
        TipoErro.TempoLimiteDependencia);

    public static readonly Erro SaldoInsuficiente = new(
        "estoque.insufficient_stock",
        "Não há saldo suficiente para todos os itens da nota fiscal.",
        TipoErro.SaldoInsuficiente);

    public static readonly Erro ProdutoEstoqueNaoEncontrado = new(
        "estoque.product_not_found",
        "Um ou mais produtos não existem ou não estão ativos no estoque.",
        TipoErro.NaoEncontrado);

    public static readonly Erro BancoIndisponivel = new(
        "database.unavailable",
        "O banco de dados está temporariamente indisponível.",
        TipoErro.DependenciaIndisponivel);

    public static readonly Erro TempoLimiteBanco = new(
        "database.timeout",
        "A operação no banco de dados excedeu o tempo limite.",
        TipoErro.TempoLimiteDependencia);

    public static readonly Erro RequisicaoCancelada = new(
        "request.cancelled",
        "A operação foi cancelada pelo cliente.",
        TipoErro.Cancelado);

    public static readonly Erro ViolacaoInvariantePersistencia = new(
        "database.invalid_data",
        "O banco de dados retornou dados incompatíveis com o domínio.",
        TipoErro.Inesperado);
}
