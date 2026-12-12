using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faturamento.Infrastructure.Persistence.Configurations;

internal sealed class InboxMensagemFaturamentoConfiguration :
    IEntityTypeConfiguration<InboxMensagemFaturamentoRegistro>
{
    public void Configure(EntityTypeBuilder<InboxMensagemFaturamentoRegistro> entidade)
    {
        entidade.ToTable("inbox_messages", tabela =>
        {
            tabela.HasCheckConstraint(
                "ck_inbox_messages_consumer_not_blank",
                "btrim(consumer) <> ''");
            tabela.HasCheckConstraint(
                "ck_inbox_messages_event_type_not_blank",
                "btrim(event_type) <> ''");
        });

        entidade.HasKey(linha => linha.MensagemId).HasName("inbox_messages_pkey");
        entidade.Property(linha => linha.MensagemId).HasColumnName("message_id");
        entidade.Property(linha => linha.Consumidor).HasColumnName("consumer")
            .HasMaxLength(128)
            .IsRequired();
        entidade.Property(linha => linha.TipoEvento).HasColumnName("event_type")
            .HasMaxLength(128)
            .IsRequired();
        entidade.Property(linha => linha.CorrelationId).HasColumnName("correlation_id")
            .HasMaxLength(128)
            .IsRequired();
        entidade.Property(linha => linha.RecebidoEm).HasColumnName("received_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
        entidade.Property(linha => linha.ProcessadoEm).HasColumnName("processed_at")
            .HasDefaultValueSql("CURRENT_TIMESTAMP");
    }
}
