using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faturamento.Infrastructure.Persistence.Configurations;

internal sealed class ChaveIdempotenciaConfiguration :
    IEntityTypeConfiguration<ChaveIdempotenciaRegistro>
{
    public void Configure(EntityTypeBuilder<ChaveIdempotenciaRegistro> entidade)
    {
        entidade.ToTable("idempotency_keys");
        entidade.HasKey(linha => new { linha.Escopo, linha.ChaveIdempotencia })
            .HasName("idempotency_keys_pkey");
        entidade.Property(linha => linha.Escopo).HasColumnName("scope").HasMaxLength(100);
        entidade.Property(linha => linha.ChaveIdempotencia).HasColumnName("idempotency_key")
            .HasMaxLength(255);
        entidade.Property(linha => linha.Status).HasColumnName("status").HasMaxLength(16)
            .HasDefaultValue("PROCESSING");
        entidade.Property(linha => linha.RecursoId).HasColumnName("resource_id");
        entidade.Property(linha => linha.BloqueadoAte).HasColumnName("locked_until");
        entidade.Property(linha => linha.AtualizadoEm).HasColumnName("updated_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.ExpiraEm).HasColumnName("expires_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP + INTERVAL '24 hours'");
        entidade.HasIndex(linha => linha.ExpiraEm)
            .HasDatabaseName("idx_idempotency_keys_expires_at");
        entidade.HasIndex(linha => linha.BloqueadoAte)
            .HasDatabaseName("idx_idempotency_keys_processing_locked_until")
            .HasFilter("status = 'PROCESSING'");
        entidade.HasIndex(linha => new { linha.Escopo, linha.RecursoId })
            .HasDatabaseName("ux_idempotency_keys_processing_resource")
            .IsUnique()
            .HasFilter("status = 'PROCESSING' AND resource_id IS NOT NULL");
    }
}
