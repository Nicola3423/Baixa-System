namespace Estoque.Domain.Common;

public static class ErrosDominio
{
    public static readonly Erro IdProdutoInvalido = new(
        "produto.invalid_id",
        "O identificador do produto deve ser um UUID válido.",
        TipoErro.Validacao);

    public static readonly Erro CodigoProdutoInvalido = new(
        "produto.invalid_code",
        "O código do produto é obrigatório e deve possuir no máximo 64 caracteres.",
        TipoErro.Validacao);

    public static readonly Erro DescricaoProdutoInvalida = new(
        "produto.invalid_description",
        "A descrição do produto é obrigatória e deve possuir no máximo 255 caracteres.",
        TipoErro.Validacao);

    public static readonly Erro SaldoInvalido = new(
        "produto.invalid_stock",
        "O saldo do produto não pode ser negativo.",
        TipoErro.Validacao);

    public static readonly Erro VersaoInvalida = new(
        "produto.invalid_version",
        "A versão esperada deve ser maior que zero.",
        TipoErro.Validacao);

    public static readonly Erro QuantidadeBaixaInvalida = new(
        "produto.invalid_debit_quantity",
        "A quantidade da baixa deve ser maior que zero.",
        TipoErro.Validacao);

    public static readonly Erro IdOperacaoInvalido = new(
        "estoque.baixa.invalid_operation_id",
        "O identificador da operação deve ser um UUID válido.",
        TipoErro.Validacao);

    public static readonly Erro ItensBaixaVazios = new(
        "estoque.baixa.empty_items",
        "A baixa deve possuir ao menos um item.",
        TipoErro.Validacao);

    public static readonly Erro ChaveIdempotenciaInvalida = new(
        "idempotency.invalid_key",
        "O header Idempotency-Key é obrigatório e deve possuir no máximo 255 caracteres.",
        TipoErro.Validacao);

    public static readonly Erro ConflitoIdempotencia = new(
        "idempotency.payload_conflict",
        "A Idempotency-Key informada já foi utilizada com outra requisição.",
        TipoErro.Conflito);

    public static readonly Erro IdempotenciaEmAndamento = new(
        "idempotency.in_progress",
        "Uma requisição com esta Idempotency-Key ainda está em processamento.",
        TipoErro.Conflito);

    public static readonly Erro DataExclusaoInvalida = new(
        "produto.invalid_deletion_date",
        "A data de exclusão não pode ser anterior à criação do produto.",
        TipoErro.Validacao);

    public static readonly Erro ProdutoNaoEncontrado = new(
        "produto.not_found",
        "Produto não encontrado.",
        TipoErro.NaoEncontrado);

    public static readonly Erro ConsultaProdutosVazia = new(
        "produto.lookup.empty",
        "Informe ao menos um produto para consulta.",
        TipoErro.Validacao);

    public static readonly Erro LimiteConsultaProdutosExcedido = new(
        "produto.lookup.too_many",
        "A consulta aceita no máximo 100 produtos.",
        TipoErro.Validacao);

    public static readonly Erro ProdutoDuplicadoNaConsulta = new(
        "produto.lookup.duplicate",
        "Cada produto pode aparecer apenas uma vez na consulta.",
        TipoErro.Validacao);

    public static readonly Erro ConsultaProdutosIncompleta = new(
        "produto.lookup.not_found",
        "Um ou mais produtos não existem ou foram excluídos.",
        TipoErro.NaoEncontrado);

    public static readonly Erro CodigoProdutoDuplicado = new(
        "produto.duplicate_code",
        "Já existe um produto ativo com o código informado.",
        TipoErro.Conflito);

    public static readonly Erro ConflitoVersao = new(
        "produto.version_conflict",
        "O produto foi alterado por outra operação. Recarregue os dados e tente novamente.",
        TipoErro.Conflito);

    public static readonly Erro AlteracaoConcorrente = new(
        "produto.concurrent_change",
        "O produto foi alterado simultaneamente. Tente novamente.",
        TipoErro.Conflito);

    public static readonly Erro SaldoInsuficiente = new(
        "produto.insufficient_stock",
        "Saldo insuficiente para realizar a baixa.",
        TipoErro.SaldoInsuficiente);

    public static readonly Erro CursorInvalido = new(
        "pagination.invalid_cursor",
        "O cursor de paginação é inválido.",
        TipoErro.Validacao);

    public static readonly Erro TamanhoPaginaInvalido = new(
        "pagination.invalid_limit",
        "O limite deve estar entre 1 e 100.",
        TipoErro.Validacao);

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
