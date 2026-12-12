namespace Faturamento.Infrastructure.Messaging;

public sealed record BaixaEstoqueEventoItem(Guid ProdutoId, int Quantidade);

public sealed record BaixaEstoqueSolicitadaEvento(
    Guid OperacaoId,
    string ChaveIdempotenciaDownstream,
    IReadOnlyList<BaixaEstoqueEventoItem> Itens,
    string CorrelationId,
    DateTimeOffset OcorridoEm);

public sealed record BaixaEstoqueItemConfirmado(Guid ProdutoId, int Saldo, long Versao);

public sealed record BaixaEstoqueConfirmadaEvento(
    Guid OperacaoId,
    bool Reexecutado,
    IReadOnlyList<BaixaEstoqueItemConfirmado> Itens,
    string CorrelationId,
    DateTimeOffset OcorridoEm);

public sealed record BaixaEstoqueRejeitadaEvento(
    Guid OperacaoId,
    string CodigoErro,
    string Motivo,
    string CorrelationId,
    DateTimeOffset OcorridoEm);

public sealed record NotaFechadaEvento(
    Guid NotaId,
    long Numero,
    DateTimeOffset FechadaEm,
    string CorrelationId,
    DateTimeOffset OcorridoEm);

public sealed record ProdutoDominioEvento(
    Guid ProdutoId,
    string Codigo,
    string Descricao,
    int Saldo,
    long Versao,
    string Acao,
    string CorrelationId,
    DateTimeOffset OcorridoEm);
