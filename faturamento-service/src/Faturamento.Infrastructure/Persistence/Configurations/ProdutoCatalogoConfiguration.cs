using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faturamento.Infrastructure.Persistence.Configurations;

internal sealed class ProdutoCatalogoConfiguration : IEntityTypeConfiguration<ProdutoCatalogoRegistro>
{
    public void Configure(EntityTypeBuilder<ProdutoCatalogoRegistro> entity)
    {
        entity.ToTable("produtos_catalogo");
        entity.HasKey(produto => produto.Id).HasName("produtos_catalogo_pkey");
        entity.Property(produto => produto.Id).HasColumnName("id");
        entity.Property(produto => produto.Codigo)
            .HasColumnName("codigo")
            .HasColumnType("character varying(64)")
            .HasMaxLength(64)
            .IsRequired();
        entity.Property(produto => produto.Descricao)
            .HasColumnName("descricao")
            .HasColumnType("character varying(200)")
            .HasMaxLength(200)
            .IsRequired();
        entity.Property(produto => produto.Ativo)
            .HasColumnName("ativo")
            .HasDefaultValue(true)
            .IsRequired();
        entity.Property(produto => produto.Versao)
            .HasColumnName("versao")
            .IsRequired();
        entity.Property(produto => produto.AtualizadoEm)
            .HasColumnName("atualizado_em")
            .HasColumnType("timestamp with time zone")
            .HasDefaultValueSql("clock_timestamp()")
            .IsRequired();
        entity.HasIndex(produto => produto.Id)
            .HasDatabaseName("ix_produtos_catalogo_ativo_id")
            .HasFilter("ativo = true");
    }
}
