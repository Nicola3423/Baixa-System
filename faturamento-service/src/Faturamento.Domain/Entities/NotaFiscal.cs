using Faturamento.Domain.Common;
using Faturamento.Domain.Enums;

namespace Faturamento.Domain.Entities;

public sealed class NotaFiscal
{
    private NotaFiscal(
        Guid id,
        long numero,
        StatusNF status,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset criadoEm,
        DateTimeOffset atualizadoEm,
        DateTimeOffset? fechadaEm)
    {
        Id = id;
        Numero = numero;
        Status = status;
        Itens = itens;
        CriadoEm = criadoEm;
        AtualizadoEm = atualizadoEm;
        FechadaEm = fechadaEm;
    }

    public Guid Id { get; }

    public long Numero { get; }

    public StatusNF Status { get; }

    public IReadOnlyList<ItemNota> Itens { get; }

    public DateTimeOffset CriadoEm { get; }

    public DateTimeOffset AtualizadoEm { get; }

    public DateTimeOffset? FechadaEm { get; }

    public static Resultado<NotaFiscal> Restaurar(
        Guid id,
        long numero,
        StatusNF status,
        IEnumerable<ItemNota>? itens,
        DateTimeOffset criadoEm,
        DateTimeOffset atualizadoEm,
        DateTimeOffset? fechadaEm)
    {
        if (id == Guid.Empty)
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.IdNotaInvalido);
        }

        if (numero <= 0)
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.NumeroNotaInvalido);
        }

        if (!Enum.IsDefined(status))
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.StatusNotaInvalido);
        }

        if (criadoEm == default || atualizadoEm < criadoEm)
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.DatasNotaInvalidas);
        }

        if ((status == StatusNF.Aberta && fechadaEm.HasValue) ||
            (status == StatusNF.Fechada && !fechadaEm.HasValue) ||
            (fechadaEm.HasValue && fechadaEm.Value < criadoEm))
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.DatasNotaInvalidas);
        }

        var vetorItens = itens?.ToArray() ?? [];
        if (vetorItens.Any(item => item.NotaFiscalId != id))
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ItemOutraNota);
        }

        return Resultado<NotaFiscal>.Sucesso(new NotaFiscal(
            id,
            numero,
            status,
            Array.AsReadOnly(vetorItens),
            criadoEm,
            atualizadoEm,
            fechadaEm));
    }

    public Resultado ValidarParaImpressao()
    {
        if (Status != StatusNF.Aberta)
        {
            return Resultado.Falha(ErrosDominio.NotaNaoAberta);
        }

        return Itens.Count == 0
            ? Resultado.Falha(ErrosDominio.NotaSemItens)
            : Resultado.Sucesso();
    }

    public Resultado<NotaFiscal> Fechar(DateTimeOffset agora)
    {
        var imprimivel = ValidarParaImpressao();
        if (imprimivel.EhFalha)
        {
            return Resultado<NotaFiscal>.Falha(imprimivel.Erro);
        }

        if (agora < CriadoEm)
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.DatasNotaInvalidas);
        }

        return Resultado<NotaFiscal>.Sucesso(new NotaFiscal(
            Id,
            Numero,
            StatusNF.Fechada,
            Itens,
            CriadoEm,
            agora,
            agora));
    }
}
