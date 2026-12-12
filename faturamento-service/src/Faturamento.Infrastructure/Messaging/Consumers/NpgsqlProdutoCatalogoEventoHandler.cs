using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;

namespace Faturamento.Infrastructure.Messaging;

public sealed class NpgsqlProdutoCatalogoEventoHandler : IProdutoCatalogoEventoHandler
{
    private readonly IProdutoCatalogoRepository _repositorio;

    public NpgsqlProdutoCatalogoEventoHandler(IProdutoCatalogoRepository repositorio)
    {
        ArgumentNullException.ThrowIfNull(repositorio);
        _repositorio = repositorio;
    }

    public async Task<ResultadoProcessamentoEvento> ProcessarAsync(
        Guid mensagemId,
        string tipoEvento,
        ProdutoDominioEvento evento,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var ativo = !string.Equals(tipoEvento, MessagingTopology.RkProdutoRemovido, StringComparison.Ordinal) &&
            !string.Equals(evento.Acao, "DELETED", StringComparison.OrdinalIgnoreCase);

        var resultado = await _repositorio.AplicarEventoProdutoAsync(
            mensagemId,
            evento.ProdutoId,
            evento.Codigo.Trim(),
            evento.Descricao.Trim(),
            evento.Versao,
            ativo,
            tipoEvento,
            correlationId,
            cancellationToken).ConfigureAwait(false);

        if (resultado.EhSucesso)
        {
            return new ResultadoProcessamentoEvento(
                resultado.Valor
                    ? StatusProcessamentoResultado.Processada
                    : StatusProcessamentoResultado.Duplicada);
        }

        if (EhFalhaTransitoria(resultado.Erro))
        {
            return new ResultadoProcessamentoEvento(
                StatusProcessamentoResultado.FalhaTransitoria,
                resultado.Erro.Codigo);
        }

        return new ResultadoProcessamentoEvento(
            StatusProcessamentoResultado.Processada,
            resultado.Erro.Codigo);
    }

    private static bool EhFalhaTransitoria(Erro erro) =>
        erro.Tipo is TipoErro.DependenciaIndisponivel
            or TipoErro.TempoLimiteDependencia
            or TipoErro.Cancelado
            or TipoErro.Conflito;
}
