using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Estoque.Infrastructure.Persistence.Configurations;

internal sealed class ChaveIdempotenciaEstoqueConfiguration :
    IEntityTypeConfiguration<ChaveIdempotenciaEstoqueRegistro>
{
    public void Configure(EntityTypeBuilder<ChaveIdempotenciaEstoqueRegistro> entidade)
    {
        entidade.ToTable("idempotency_keys", tabela =>
        {
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_scope_not_blank",
                "btrim(scope) <> ''");
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_key_not_blank",
                "btrim(idempotency_key) <> ''");
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_request_hash",
                "request_hash ~ '^[[:xdigit:]]{64}$'");
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_status",
                "status IN ('PROCESSING', 'COMPLETED', 'FAILED')");
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_response_status",
                "response_status IS NULL OR response_status BETWEEN 100 AND 599");
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_completed_response",
                "status <> 'COMPLETED' OR response_status IS NOT NULL");
            tabela.HasCheckConstraint(
                "ck_idempotency_keys_expiration",
                "expires_at > created_at");
        });

        entidade.HasKey(linha => new { linha.Escopo, linha.ChaveIdempotencia })
            .HasName("idempotency_keys_pkey");
        entidade.Property(linha => linha.Escopo).HasColumnName("scope").HasMaxLength(100)
            .IsRequired();
        entidade.Property(linha => linha.ChaveIdempotencia).HasColumnName("idempotency_key")
            .HasMaxLength(255)
            .IsRequired();
        entidade.Property(linha => linha.HashRequisicao).HasColumnName("request_hash")
            .HasMaxLength(64)
            .IsRequired();
        entidade.Property(linha => linha.Status).HasColumnName("status").HasMaxLength(16)
            .HasDefaultValue("PROCESSING")
            .IsRequired();
        entidade.Property(linha => linha.StatusResposta).HasColumnName("response_status");
        entidade.Property(linha => linha.CabecalhosResposta).HasColumnName("response_headers")
            .HasColumnType("jsonb");
        entidade.Property(linha => linha.CorpoResposta).HasColumnName("response_body")
            .HasColumnType("jsonb");
        entidade.Property(linha => linha.RecursoId).HasColumnName("resource_id");
        entidade.Property(linha => linha.BloqueadoAte).HasColumnName("locked_until");
        entidade.Property(linha => linha.CriadoEm).HasColumnName("created_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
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
            .HasDatabaseName("ux_idempotency_keys_scope_resource_active")
            .IsUnique()
            .HasFilter("resource_id IS NOT NULL AND status IN ('PROCESSING', 'COMPLETED')");
    }
}
