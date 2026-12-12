using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;

namespace Faturamento.Infrastructure.Messaging;

public sealed class NpgsqlResultadoBaixaEventoHandler : IResultadoBaixaEventoHandler
{
    private readonly IImpressaoAssincronaRepository _repositorio;

    public NpgsqlResultadoBaixaEventoHandler(IImpressaoAssincronaRepository repositorio)
    {
        ArgumentNullException.ThrowIfNull(repositorio);
        _repositorio = repositorio;
    }

    public async Task<ResultadoProcessamentoEvento> ProcessarConfirmacaoAsync(
        Guid mensagemId,
        BaixaEstoqueConfirmadaEvento evento,
        string correlationId,
        string? traceParent,
        string? traceState,
        CancellationToken cancellationToken)
    {
        var resultado = await _repositorio.ConcluirPorEventoAsync(
            mensagemId,
            evento.OperacaoId,
            correlationId,
            traceParent,
            traceState,
            cancellationToken).ConfigureAwait(false);

        return MapearResultado(resultado);
    }

    public async Task<ResultadoProcessamentoEvento> ProcessarRejeicaoAsync(
        Guid mensagemId,
        BaixaEstoqueRejeitadaEvento evento,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var resultado = await _repositorio.RegistrarRejeicaoPorEventoAsync(
            mensagemId,
            evento.OperacaoId,
            evento.CodigoErro,
            evento.Motivo,
            correlationId,
            cancellationToken).ConfigureAwait(false);

        return MapearResultado(resultado);
    }

    private static ResultadoProcessamentoEvento MapearResultado(Resultado<bool> resultado)
    {
        if (resultado.EhSucesso)
        {
            return resultado.Valor
                ? new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Processada)
                : new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Duplicada);
        }

        if (resultado.Erro.Tipo is TipoErro.DependenciaIndisponivel or
            TipoErro.TempoLimiteDependencia or
            TipoErro.Cancelado or
            TipoErro.Conflito)
        {
            return new ResultadoProcessamentoEvento(
                StatusProcessamentoResultado.FalhaTransitoria,
                resultado.Erro.Codigo);
        }

        // Nota inexistente/removida ou erro determinístico já não se beneficia de retentativa infinita.
        return new ResultadoProcessamentoEvento(
            StatusProcessamentoResultado.Processada,
            resultado.Erro.Codigo);
    }
}
