using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faturamento.Infrastructure.Persistence.Configurations;

internal sealed class OutboxMensagemFaturamentoConfiguration :
    IEntityTypeConfiguration<OutboxMensagemFaturamentoRegistro>
{
    public void Configure(EntityTypeBuilder<OutboxMensagemFaturamentoRegistro> entidade)
    {
        entidade.ToTable("outbox_messages", tabela =>
        {
            tabela.HasCheckConstraint(
                "ck_outbox_messages_event_type_not_blank",
                "btrim(event_type) <> ''");
            tabela.HasCheckConstraint(
                "ck_outbox_messages_routing_key_not_blank",
                "btrim(routing_key) <> ''");
            tabela.HasCheckConstraint(
                "ck_outbox_messages_status",
                "status IN ('PENDING', 'PUBLISHED', 'FAILED')");
            tabela.HasCheckConstraint(
                "ck_outbox_messages_attempts_non_negative",
                "attempts >= 0");
        });

        entidade.HasKey(linha => linha.Id).HasName("outbox_messages_pkey");
        entidade.Property(linha => linha.Id).HasColumnName("id")
            .HasDefaultValueSql("gen_random_uuid()");
        entidade.Property(linha => linha.TipoEvento).HasColumnName("event_type")
            .HasMaxLength(128)
            .IsRequired();
        entidade.Property(linha => linha.ChaveRoteamento).HasColumnName("routing_key")
            .HasMaxLength(128)
            .IsRequired();
        entidade.Property(linha => linha.AgregadoId).HasColumnName("aggregate_id");
        entidade.Property(linha => linha.Payload).HasColumnName("payload")
            .HasColumnType("jsonb")
            .IsRequired();
        entidade.Property(linha => linha.CorrelationId).HasColumnName("correlation_id")
            .HasMaxLength(128)
            .IsRequired();
        entidade.Property(linha => linha.TraceParent).HasColumnName("traceparent")
            .HasMaxLength(128);
        entidade.Property(linha => linha.TraceState).HasColumnName("tracestate")
            .HasMaxLength(512);
        entidade.Property(linha => linha.Status).HasColumnName("status")
            .HasMaxLength(16)
            .HasDefaultValue("PENDING")
            .IsRequired();
        entidade.Property(linha => linha.Tentativas).HasColumnName("attempts")
            .HasDefaultValue(0);
        entidade.Property(linha => linha.ProximaTentativaEm).HasColumnName("next_attempt_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.CriadoEm).HasColumnName("created_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.PublicadoEm).HasColumnName("published_at");
        entidade.Property(linha => linha.UltimoErro).HasColumnName("last_error");
        entidade.HasIndex(linha => new { linha.ProximaTentativaEm, linha.CriadoEm })
            .HasDatabaseName("idx_outbox_messages_pending")
            .HasFilter("status = 'PENDING'");
    }
}
