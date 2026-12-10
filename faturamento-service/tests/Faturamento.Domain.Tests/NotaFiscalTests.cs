using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Domain.Tests;

public sealed class NotaFiscalTests
{
    private static readonly DateTimeOffset CriadoEm =
        new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Restaurar_AceitaNotaAbertaConsistente()
    {
        var notaId = Guid.NewGuid();
        var item = CriarItem(notaId);

        var resultado = NotaFiscal.Restaurar(
            notaId,
            42,
            StatusNF.Aberta,
            [item],
            CriadoEm,
            CriadoEm,
            null);

        Assert.True(resultado.EhSucesso);
        Assert.Equal(StatusNF.Aberta, resultado.Valor!.Status);
        Assert.Single(resultado.Valor.Itens);
    }

    [Fact]
    public void Restaurar_RejeitaItemDeOutraNota()
    {
        var resultado = NotaFiscal.Restaurar(
            Guid.NewGuid(),
            42,
            StatusNF.Aberta,
            [CriarItem(Guid.NewGuid())],
            CriadoEm,
            CriadoEm,
            null);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.ItemOutraNota, resultado.Erro);
    }

    [Theory]
    [InlineData(StatusNF.Aberta, true)]
    [InlineData(StatusNF.Fechada, false)]
    public void Restaurar_ValidaDataFechamentoPorStatus(StatusNF status, bool possuiDataFechamento)
    {
        var notaId = Guid.NewGuid();
        var resultado = NotaFiscal.Restaurar(
            notaId,
            42,
            status,
            [CriarItem(notaId)],
            CriadoEm,
            CriadoEm,
            possuiDataFechamento ? CriadoEm : null);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.DatasNotaInvalidas, resultado.Erro);
    }

    [Fact]
    public void ValidarParaImpressao_RejeitaNotaSemItens()
    {
        var nota = NotaFiscal.Restaurar(
            Guid.NewGuid(),
            42,
            StatusNF.Aberta,
            [],
            CriadoEm,
            CriadoEm,
            null).Valor!;

        var resultado = nota.ValidarParaImpressao();

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.NotaSemItens, resultado.Erro);
    }

    [Fact]
    public void Fechar_TransicionaNotaAbertaEPreservaItens()
    {
        var notaId = Guid.NewGuid();
        var nota = NotaFiscal.Restaurar(
            notaId,
            42,
            StatusNF.Aberta,
            [CriarItem(notaId)],
            CriadoEm,
            CriadoEm,
            null).Valor!;
        var fechadaEm = CriadoEm.AddMinutes(1);

        var resultado = nota.Fechar(fechadaEm);

        Assert.True(resultado.EhSucesso);
        Assert.Equal(StatusNF.Fechada, resultado.Valor!.Status);
        Assert.Equal(fechadaEm, resultado.Valor.FechadaEm);
        Assert.Equal(fechadaEm, resultado.Valor.AtualizadoEm);
        Assert.Single(resultado.Valor.Itens);
    }

    [Fact]
    public void Fechar_RejeitaNotaJaFechada()
    {
        var notaId = Guid.NewGuid();
        var nota = NotaFiscal.Restaurar(
            notaId,
            42,
            StatusNF.Fechada,
            [CriarItem(notaId)],
            CriadoEm,
            CriadoEm,
            CriadoEm).Valor!;

        var resultado = nota.Fechar(CriadoEm.AddMinutes(1));

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.NotaNaoAberta, resultado.Erro);
    }

    [Theory]
    [InlineData("ABERTA", StatusNF.Aberta)]
    [InlineData("FECHADA", StatusNF.Fechada)]
    public void StatusNFStorage_ConverteValoresBancoIdaEVolta(string armazenado, StatusNF esperado)
    {
        Assert.True(StatusNFStorage.TentarInterpretar(armazenado, out var interpretado));
        Assert.Equal(esperado, interpretado);
        Assert.Equal(armazenado, interpretado.ParaValorBanco());
    }

    [Fact]
    public void ItemNotaRestaurar_RejeitaQuantidadeNaoPositiva()
    {
        var item = ItemNota.Restaurar(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "SKU-1",
            "Produto",
            0,
            CriadoEm);

        Assert.True(item.EhFalha);
        Assert.Equal(ErrosDominio.QuantidadeItemInvalida, item.Erro);
    }

    private static ItemNota CriarItem(Guid notaId, int quantidade = 2) =>
        ItemNota.Restaurar(
            Guid.NewGuid(),
            notaId,
            Guid.NewGuid(),
            "SKU-1",
            "Produto",
            quantidade,
            CriadoEm).Valor!;
}
