using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faturamento.Infrastructure.Persistence.Configurations;

internal sealed class ItemNotaConfiguration : IEntityTypeConfiguration<ItemNotaRegistro>
{
    public void Configure(EntityTypeBuilder<ItemNotaRegistro> entidade)
    {
        entidade.ToTable("itens_nota_fiscal");
        entidade.HasKey(linha => linha.Id).HasName("itens_nota_fiscal_pkey");
        entidade.Property(linha => linha.Id).HasColumnName("id")
            .HasDefaultValueSql("gen_random_uuid()");
        entidade.Property(linha => linha.NotaFiscalId).HasColumnName("nota_fiscal_id");
        entidade.Property(linha => linha.ProdutoId).HasColumnName("produto_id");
        entidade.Property(linha => linha.ProdutoCodigo)
            .HasColumnName("produto_codigo")
            .HasMaxLength(64);
        entidade.Property(linha => linha.ProdutoDescricao)
            .HasColumnName("produto_descricao")
            .HasMaxLength(255);
        entidade.Property(linha => linha.Quantidade).HasColumnName("quantidade");
        entidade.Property(linha => linha.CriadoEm).HasColumnName("created_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.HasIndex(linha => linha.NotaFiscalId)
            .HasDatabaseName("idx_itens_nota_fiscal_nota_id");
        entidade.HasIndex(linha => linha.ProdutoId)
            .HasDatabaseName("idx_itens_nota_fiscal_produto_id");
    }
}
