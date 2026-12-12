using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;

namespace Faturamento.Application.UseCases;

public interface IImprimirNotaUseCase
{
    Task<Resultado<ImprimirNotaResultado>> ExecutarAsync(
        Guid notaId,
        string? chaveIdempotencia,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken);
}

public sealed class ImprimirNotaUseCase : IImprimirNotaUseCase
{
    public const string EscopoIdempotencia = "notas-fiscais.imprimir";
    public const int TamanhoMaximoChaveIdempotencia = 255;

    private readonly IImpressaoRepository _repositorio;
    private readonly IEstoqueClient _estoqueClient;
    private readonly IImpressaoAssincronaRepository? _repositorioAssincrono;

    public ImprimirNotaUseCase(
        IImpressaoRepository repositorio,
        IEstoqueClient estoqueClient,
        IImpressaoAssincronaRepository? repositorioAssincrono = null)
    {
        _repositorio = repositorio;
        _estoqueClient = estoqueClient;
        _repositorioAssincrono = repositorioAssincrono;
    }

    public async Task<Resultado<ImprimirNotaResultado>> ExecutarAsync(
        Guid notaId,
        string? chaveIdempotencia,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        if (notaId == Guid.Empty)
        {
            return Resultado<ImprimirNotaResultado>.Falha(ErrosDominio.IdNotaInvalido);
        }

        if (string.IsNullOrWhiteSpace(chaveIdempotencia))
        {
            return Resultado<ImprimirNotaResultado>.Falha(ErrosDominio.ChaveIdempotenciaObrigatoria);
        }

        var chaveNormalizada = chaveIdempotencia.Trim();
        if (chaveNormalizada.Length > TamanhoMaximoChaveIdempotencia || chaveNormalizada.Any(char.IsControl))
        {
            return Resultado<ImprimirNotaResultado>.Falha(ErrosDominio.ChaveIdempotenciaInvalida);
        }

        var hashRequisicao = CalcularHashRequisicao(notaId);
        var reserva = await _repositorio.TentarReservarAsync(
            notaId,
            EscopoIdempotencia,
            chaveNormalizada,
            hashRequisicao,
            cancellationToken).ConfigureAwait(false);
        if (reserva.EhFalha)
        {
            return Resultado<ImprimirNotaResultado>.Falha(reserva.Erro);
        }

        var nota = reserva.Valor!.NotaFiscal;
        if (reserva.Valor.Reexecutado)
        {
            return Resultado<ImprimirNotaResultado>.Sucesso(ParaResultado(nota, reexecutado: true));
        }

        var imprimivel = nota.ValidarParaImpressao();
        if (imprimivel.EhFalha)
        {
            await LiberarReservaPorFalhaAsync(
                notaId,
                chaveNormalizada,
                hashRequisicao,
                imprimivel.Erro).ConfigureAwait(false);
            return Resultado<ImprimirNotaResultado>.Falha(imprimivel.Erro);
        }

        var itensEstoque = AgregarItens(nota.Itens);
        if (itensEstoque.EhFalha)
        {
            await LiberarReservaPorFalhaAsync(
                notaId,
                chaveNormalizada,
                hashRequisicao,
                itensEstoque.Erro).ConfigureAwait(false);
            return Resultado<ImprimirNotaResultado>.Falha(itensEstoque.Erro);
        }

        var requisicaoEstoque = new BaixaEstoqueRequest(
            notaId,
            CriarChaveIdempotenciaDownstream(notaId),
            itensEstoque.Valor!);
        var resultadoEstoque = await _estoqueClient.BaixarAsync(
            requisicaoEstoque,
            correlationId,
            autorizacao,
            cancellationToken).ConfigureAwait(false);
        if (resultadoEstoque.EhFalha)
        {
            if (EhRejeicaoConfirmadaEstoque(resultadoEstoque.Erro))
            {
                await LiberarReservaPorFalhaAsync(
                    notaId,
                    chaveNormalizada,
                    hashRequisicao,
                    resultadoEstoque.Erro).ConfigureAwait(false);
            }
            else
            {
                await LiberarReservaParaRetentativaAsync(
                    notaId,
                    chaveNormalizada,
                    hashRequisicao,
                    correlationId).ConfigureAwait(false);
            }

            return Resultado<ImprimirNotaResultado>.Falha(resultadoEstoque.Erro);
        }

        var concluida = await _repositorio.ConcluirAsync(
            notaId,
            EscopoIdempotencia,
            chaveNormalizada,
            hashRequisicao,
            cancellationToken).ConfigureAwait(false);
        return concluida.EhSucesso
            ? Resultado<ImprimirNotaResultado>.Sucesso(ParaResultado(concluida.Valor!, reexecutado: false))
            : Resultado<ImprimirNotaResultado>.Falha(concluida.Erro);
    }

    public static string CriarChaveIdempotenciaDownstream(Guid notaId) =>
        $"nf-impressao:{notaId:D}";

    internal static string CalcularHashRequisicao(Guid notaId)
    {
        var requisicaoCanonica = $"POST\n/notas/{notaId:D}/imprimir";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requisicaoCanonica));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task LiberarReservaPorFalhaAsync(
        Guid notaId,
        string chaveIdempotencia,
        string hashRequisicao,
        Erro motivo)
    {
        // A limpeza não deve herdar o cancelamento de uma requisição HTTP já abortada.
        // O repositório ainda aplica seu próprio limite de cinco segundos.
        await _repositorio.RegistrarFalhaAsync(
            notaId,
            EscopoIdempotencia,
            chaveIdempotencia,
            hashRequisicao,
            motivo,
            CancellationToken.None).ConfigureAwait(false);
    }

    private async Task LiberarReservaParaRetentativaAsync(
        Guid notaId,
        string chaveIdempotencia,
        string hashRequisicao,
        string correlationId)
    {
        // Timeout, cancelamento e falhas de transporte não comprovam se a transação
        // remota no estoque foi confirmada. Mantém PROCESSING para bloquear edições
        // na nota, mas expira o lease para permitir replay seguro imediato e agenda
        // reconciliação assíncrona via Outbox/RabbitMQ.
        await _repositorio.LiberarReservaParaRetentativaAsync(
            notaId,
            EscopoIdempotencia,
            chaveIdempotencia,
            hashRequisicao,
            CancellationToken.None).ConfigureAwait(false);

        if (_repositorioAssincrono is not null)
        {
            var atividade = Activity.Current;
            await _repositorioAssincrono.EnfileirarReconciliacaoAsync(
                notaId,
                CriarChaveIdempotenciaDownstream(notaId),
                string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("D") : correlationId,
                atividade?.Id,
                atividade?.TraceStateString,
                CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool EhRejeicaoConfirmadaEstoque(Erro erro) =>
        erro.Tipo is TipoErro.Validacao or TipoErro.SaldoInsuficiente;

    private static Resultado<IReadOnlyList<BaixaEstoqueItem>> AgregarItens(
        IReadOnlyList<ItemNota> itens)
    {
        var agregados = new List<BaixaEstoqueItem>();
        foreach (var grupo in itens.GroupBy(item => item.ProdutoId))
        {
            var quantidade = grupo.Sum(item => (long)item.Quantidade);
            if (quantidade is <= 0 or > int.MaxValue)
            {
                return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Falha(
                    ErrosDominio.QuantidadeItemInvalida);
            }

            agregados.Add(new BaixaEstoqueItem(grupo.Key, (int)quantidade));
        }

        return Resultado<IReadOnlyList<BaixaEstoqueItem>>.Sucesso(agregados);
    }

    private static ImprimirNotaResultado ParaResultado(NotaFiscal nota, bool reexecutado) => new(
        nota.Id,
        nota.Numero,
        nota.Status,
        nota.FechadaEm,
        reexecutado);
}
