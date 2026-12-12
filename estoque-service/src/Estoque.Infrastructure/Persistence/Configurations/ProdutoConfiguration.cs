using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Estoque.Infrastructure.Persistence.Configurations;

internal sealed class ProdutoConfiguration : IEntityTypeConfiguration<ProdutoRegistro>
{
    public void Configure(EntityTypeBuilder<ProdutoRegistro> entidade)
    {
        entidade.ToTable("produtos", tabela =>
        {
            tabela.HasCheckConstraint(
                "ck_produtos_codigo_not_blank",
                "btrim(codigo) <> ''");
            tabela.HasCheckConstraint(
                "ck_produtos_descricao_not_blank",
                "btrim(descricao) <> ''");
            tabela.HasCheckConstraint("ck_produtos_saldo_non_negative", "saldo >= 0");
            tabela.HasCheckConstraint("ck_produtos_version_positive", "version > 0");
            tabela.HasCheckConstraint(
                "ck_produtos_deleted_at",
                "deleted_at IS NULL OR deleted_at >= created_at");
        });

        entidade.HasKey(linha => linha.Id).HasName("produtos_pkey");
        entidade.Property(linha => linha.Id).HasColumnName("id")
            .HasDefaultValueSql("gen_random_uuid()");
        entidade.Property(linha => linha.Codigo).HasColumnName("codigo").HasMaxLength(64)
            .IsRequired();
        entidade.Property(linha => linha.Descricao).HasColumnName("descricao").HasMaxLength(255)
            .IsRequired();
        entidade.Property(linha => linha.Saldo).HasColumnName("saldo").HasDefaultValue(0);
        entidade.Property(linha => linha.Versao).HasColumnName("version")
            .HasDefaultValue(1L)
            .IsConcurrencyToken();
        entidade.Property(linha => linha.CriadoEm).HasColumnName("created_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.AtualizadoEm).HasColumnName("updated_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.ExcluidoEm).HasColumnName("deleted_at")
            .HasComment(
                "Soft delete: produtos removidos permanecem armazenados e nao participam dos indices de ativos.");
        entidade.HasIndex(linha => linha.Codigo)
            .HasDatabaseName("ux_produtos_codigo_ativos_covering")
            .IsUnique()
            .HasFilter("deleted_at IS NULL")
            .IncludeProperties(linha => new
            {
                linha.Id,
                linha.Descricao,
                linha.Saldo,
                linha.Versao,
                linha.CriadoEm,
                linha.AtualizadoEm,
            });
        entidade.HasQueryFilter(linha => linha.ExcluidoEm == null);
    }
}
