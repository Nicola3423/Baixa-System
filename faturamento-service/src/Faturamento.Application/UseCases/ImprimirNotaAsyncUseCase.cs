using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;

namespace Faturamento.Application.UseCases;

public interface IImprimirNotaAsyncUseCase
{
    Task<Resultado<ImprimirNotaAsyncResultado>> ExecutarAsync(
        Guid notaId,
        string? chaveIdempotencia,
        string correlationId,
        CancellationToken cancellationToken);
}

public sealed class ImprimirNotaAsyncUseCase : IImprimirNotaAsyncUseCase
{
    private readonly IImpressaoAssincronaRepository _repositorio;

    public ImprimirNotaAsyncUseCase(IImpressaoAssincronaRepository repositorio)
    {
        ArgumentNullException.ThrowIfNull(repositorio);
        _repositorio = repositorio;
    }

    public async Task<Resultado<ImprimirNotaAsyncResultado>> ExecutarAsync(
        Guid notaId,
        string? chaveIdempotencia,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (notaId == Guid.Empty)
        {
            return Resultado<ImprimirNotaAsyncResultado>.Falha(ErrosDominio.IdNotaInvalido);
        }

        if (string.IsNullOrWhiteSpace(chaveIdempotencia))
        {
            return Resultado<ImprimirNotaAsyncResultado>.Falha(
                ErrosDominio.ChaveIdempotenciaObrigatoria);
        }

        var chaveNormalizada = chaveIdempotencia.Trim();
        if (chaveNormalizada.Length > ImprimirNotaUseCase.TamanhoMaximoChaveIdempotencia ||
            chaveNormalizada.Any(char.IsControl))
        {
            return Resultado<ImprimirNotaAsyncResultado>.Falha(
                ErrosDominio.ChaveIdempotenciaInvalida);
        }

        var correlationNormalizado = string.IsNullOrWhiteSpace(correlationId)
            ? Guid.NewGuid().ToString("D")
            : correlationId.Trim();
        var hashRequisicao = CalcularHashRequisicao(notaId);
        var atividade = Activity.Current;

        var reserva = await _repositorio.SolicitarImpressaoAssincronaAsync(
            notaId,
            ImprimirNotaUseCase.EscopoIdempotencia,
            chaveNormalizada,
            hashRequisicao,
            ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
            correlationNormalizado,
            atividade?.Id,
            atividade?.TraceStateString,
            cancellationToken).ConfigureAwait(false);

        if (reserva.EhFalha)
        {
            return Resultado<ImprimirNotaAsyncResultado>.Falha(reserva.Erro);
        }

        var valor = reserva.Valor!;
        return Resultado<ImprimirNotaAsyncResultado>.Sucesso(new ImprimirNotaAsyncResultado(
            valor.NotaId,
            valor.NotaId,
            valor.Numero,
            valor.Status,
            valor.FechadaEm,
            correlationNormalizado,
            valor.Reexecutado));
    }

    public static string CalcularHashRequisicao(Guid notaId)
    {
        var requisicaoCanonica = $"POST\n/notas/{notaId:D}/imprimir-async";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requisicaoCanonica));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
