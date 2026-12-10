using Estoque.Domain.Common;
using Estoque.Domain.Entities;

namespace Estoque.Domain.Tests;

public sealed class ProdutoTests
{
    private static readonly DateTimeOffset Agora = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _provedorTempo = new ProvedorTempoFixo(Agora);

    [Fact]
    public void Criar_NormalizaEntradaEIniciaNaVersaoUm()
    {
        var resultado = Produto.Criar("  SKU-001  ", "  Produto teste  ", 10, _provedorTempo);

        Assert.True(resultado.EhSucesso);
        Assert.NotEqual(Guid.Empty, resultado.Valor!.Id);
        Assert.Equal("SKU-001", resultado.Valor.Codigo.Valor);
        Assert.Equal("Produto teste", resultado.Valor.Descricao.Valor);
        Assert.Equal(10, resultado.Valor.Saldo);
        Assert.Equal(1, resultado.Valor.Versao);
        Assert.Equal(Agora, resultado.Valor.CriadoEm);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Criar_RejeitaCodigoAusente(string? codigo)
    {
        var resultado = Produto.Criar(codigo, "Produto", 0, _provedorTempo);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.CodigoProdutoInvalido, resultado.Erro);
    }

    [Fact]
    public void Criar_RejeitaCodigoAcimaDoLimiteDoBanco()
    {
        var resultado = Produto.Criar(new string('A', 65), "Produto", 0, _provedorTempo);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.CodigoProdutoInvalido, resultado.Erro);
    }

    [Fact]
    public void Criar_RejeitaSaldoNegativo()
    {
        var resultado = Produto.Criar("SKU", "Produto", -1, _provedorTempo);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.SaldoInvalido, resultado.Erro);
    }

    [Fact]
    public void Restaurar_RejeitaVersaoNaoPositiva()
    {
        var resultado = Produto.Restaurar(
            Guid.NewGuid(),
            "SKU",
            "Produto",
            0,
            0,
            Agora,
            Agora,
            null);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.VersaoInvalida, resultado.Erro);
    }

    [Fact]
    public void Restaurar_RejeitaExclusaoAnteriorACriacao()
    {
        var resultado = Produto.Restaurar(
            Guid.NewGuid(),
            "SKU",
            "Produto",
            0,
            1,
            Agora,
            Agora,
            Agora.AddSeconds(-1));

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.DataExclusaoInvalida, resultado.Erro);
    }

    private sealed class ProvedorTempoFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }
}
