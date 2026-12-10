namespace Faturamento.Domain.Common;

public enum TipoErro
{
    Nenhum = 0,
    Validacao,
    NaoEncontrado,
    Conflito,
    SaldoInsuficiente,
    DependenciaIndisponivel,
    TempoLimiteDependencia,
    Cancelado,
    Inesperado,
}
