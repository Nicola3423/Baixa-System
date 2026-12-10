using Faturamento.Domain.Common;

namespace Faturamento.Domain.Entities;

public sealed class ItemNota
{
    public const int TamanhoMaximoCodigoProduto = 64;
    public const int TamanhoMaximoDescricaoProduto = 255;

    private ItemNota(
        Guid id,
        Guid notaFiscalId,
        Guid produtoId,
        string produtoCodigo,
        string produtoDescricao,
        int quantidade,
        DateTimeOffset criadoEm)
    {
        Id = id;
        NotaFiscalId = notaFiscalId;
        ProdutoId = produtoId;
        ProdutoCodigo = produtoCodigo;
        ProdutoDescricao = produtoDescricao;
        Quantidade = quantidade;
        CriadoEm = criadoEm;
    }

    public Guid Id { get; }

    public Guid NotaFiscalId { get; }

    public Guid ProdutoId { get; }

    public string ProdutoCodigo { get; }

    public string ProdutoDescricao { get; }

    public int Quantidade { get; }

    public DateTimeOffset CriadoEm { get; }

    public static Resultado<ItemNota> Restaurar(
        Guid id,
        Guid notaFiscalId,
        Guid produtoId,
        string? produtoCodigo,
        string? produtoDescricao,
        int quantidade,
        DateTimeOffset criadoEm)
    {
        if (id == Guid.Empty)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.IdItemInvalido);
        }

        if (notaFiscalId == Guid.Empty)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.IdNotaItemInvalido);
        }

        if (produtoId == Guid.Empty)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.IdProdutoItemInvalido);
        }

        var codigoNormalizado = produtoCodigo?.Trim();
        if (string.IsNullOrWhiteSpace(codigoNormalizado) ||
            codigoNormalizado.Length > TamanhoMaximoCodigoProduto)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.CodigoProdutoItemInvalido);
        }

        var descricaoNormalizada = produtoDescricao?.Trim();
        if (string.IsNullOrWhiteSpace(descricaoNormalizada) ||
            descricaoNormalizada.Length > TamanhoMaximoDescricaoProduto)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.DescricaoProdutoItemInvalida);
        }

        if (quantidade <= 0)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.QuantidadeItemInvalida);
        }

        if (criadoEm == default)
        {
            return Resultado<ItemNota>.Falha(ErrosDominio.DatasItemInvalidas);
        }

        return Resultado<ItemNota>.Sucesso(new ItemNota(
            id,
            notaFiscalId,
            produtoId,
            codigoNormalizado,
            descricaoNormalizada,
            quantidade,
            criadoEm));
    }
}
