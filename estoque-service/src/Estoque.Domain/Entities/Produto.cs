using Estoque.Domain.Common;
using Estoque.Domain.ValueObjects;

namespace Estoque.Domain.Entities;

public sealed class Produto
{
    private Produto(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        int saldo,
        long versao,
        DateTimeOffset criadoEm,
        DateTimeOffset atualizadoEm,
        DateTimeOffset? excluidoEm)
    {
        Id = id;
        Codigo = codigo;
        Descricao = descricao;
        Saldo = saldo;
        Versao = versao;
        CriadoEm = criadoEm;
        AtualizadoEm = atualizadoEm;
        ExcluidoEm = excluidoEm;
    }

    public Guid Id { get; }

    public ProdutoCodigo Codigo { get; }

    public ProdutoDescricao Descricao { get; }

    public int Saldo { get; }

    public long Versao { get; }

    public DateTimeOffset CriadoEm { get; }

    public DateTimeOffset AtualizadoEm { get; }

    public DateTimeOffset? ExcluidoEm { get; }

    public static Resultado<Produto> Criar(
        string? codigo,
        string? descricao,
        int saldo,
        TimeProvider provedorTempo)
    {
        ArgumentNullException.ThrowIfNull(provedorTempo);

        var resultadoCodigo = ProdutoCodigo.Criar(codigo);
        if (resultadoCodigo.EhFalha)
        {
            return Resultado<Produto>.Falha(resultadoCodigo.Erro);
        }

        var resultadoDescricao = ProdutoDescricao.Criar(descricao);
        if (resultadoDescricao.EhFalha)
        {
            return Resultado<Produto>.Falha(resultadoDescricao.Erro);
        }

        if (saldo < 0)
        {
            return Resultado<Produto>.Falha(ErrosDominio.SaldoInvalido);
        }

        var agora = provedorTempo.GetUtcNow();
        return Resultado<Produto>.Sucesso(new Produto(
            Guid.NewGuid(),
            resultadoCodigo.Valor!,
            resultadoDescricao.Valor!,
            saldo,
            1,
            agora,
            agora,
            null));
    }

    public static Resultado<Produto> Restaurar(
        Guid id,
        string? codigo,
        string? descricao,
        int saldo,
        long versao,
        DateTimeOffset criadoEm,
        DateTimeOffset atualizadoEm,
        DateTimeOffset? excluidoEm)
    {
        if (id == Guid.Empty)
        {
            return Resultado<Produto>.Falha(ErrosDominio.IdProdutoInvalido);
        }

        var resultadoCodigo = ProdutoCodigo.Criar(codigo);
        if (resultadoCodigo.EhFalha)
        {
            return Resultado<Produto>.Falha(resultadoCodigo.Erro);
        }

        var resultadoDescricao = ProdutoDescricao.Criar(descricao);
        if (resultadoDescricao.EhFalha)
        {
            return Resultado<Produto>.Falha(resultadoDescricao.Erro);
        }

        if (saldo < 0)
        {
            return Resultado<Produto>.Falha(ErrosDominio.SaldoInvalido);
        }

        if (versao <= 0)
        {
            return Resultado<Produto>.Falha(ErrosDominio.VersaoInvalida);
        }

        if (excluidoEm.HasValue && excluidoEm.Value < criadoEm)
        {
            return Resultado<Produto>.Falha(ErrosDominio.DataExclusaoInvalida);
        }

        return Resultado<Produto>.Sucesso(new Produto(
            id,
            resultadoCodigo.Valor!,
            resultadoDescricao.Valor!,
            saldo,
            versao,
            criadoEm,
            atualizadoEm,
            excluidoEm));
    }
}
