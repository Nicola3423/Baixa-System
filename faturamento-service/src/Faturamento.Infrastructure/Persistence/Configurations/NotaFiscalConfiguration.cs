using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faturamento.Infrastructure.Persistence.Configurations;

internal sealed class NotaFiscalConfiguration : IEntityTypeConfiguration<NotaFiscalRegistro>
{
    public void Configure(EntityTypeBuilder<NotaFiscalRegistro> entidade)
    {
        entidade.ToTable("notas_fiscais");
        entidade.HasKey(linha => linha.Id).HasName("notas_fiscais_pkey");
        entidade.HasAlternateKey(linha => linha.Numero).HasName("notas_fiscais_numero_key");
        entidade.Property(linha => linha.Id).HasColumnName("id")
            .HasDefaultValueSql("gen_random_uuid()");
        entidade.Property(linha => linha.Numero)
            .HasColumnName("numero")
            .HasDefaultValueSql("nextval('notas_fiscais_numero_seq')")
            .ValueGeneratedOnAdd();
        entidade.Property(linha => linha.Status).HasColumnName("status").HasMaxLength(10)
            .HasDefaultValue("ABERTA");
        entidade.Property(linha => linha.CriadoEm).HasColumnName("created_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.AtualizadoEm).HasColumnName("updated_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.FechadaEm).HasColumnName("fechada_at");
        entidade.HasIndex(linha => linha.Status)
            .HasDatabaseName("idx_notas_fiscais_status_aberta")
            .HasFilter("status = 'ABERTA'");
        entidade.HasMany(linha => linha.Itens)
            .WithOne(linha => linha.NotaFiscal)
            .HasForeignKey(linha => linha.NotaFiscalId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
