using Microsoft.EntityFrameworkCore;

namespace Estoque.Infrastructure.Persistence;

public sealed class EstoqueDbContext : DbContext
{
    public EstoqueDbContext(DbContextOptions<EstoqueDbContext> options)
        : base(options)
    {
    }

    public DbSet<ProdutoRegistro> Produtos => Set<ProdutoRegistro>();

    public DbSet<ChaveIdempotenciaEstoqueRegistro> ChavesIdempotencia =>
        Set<ChaveIdempotenciaEstoqueRegistro>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        ConfigurarModelo(modelBuilder);

    public static void ConfigurarModelo(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProdutoRegistro>(entidade =>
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
        });

        modelBuilder.Entity<ChaveIdempotenciaEstoqueRegistro>(entidade =>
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
                .HasFilter(
                    "resource_id IS NOT NULL AND status IN ('PROCESSING', 'COMPLETED')");
        });
    }
}

public sealed class ProdutoRegistro
{
    public Guid Id { get; set; }

    public string Codigo { get; set; } = string.Empty;

    public string Descricao { get; set; } = string.Empty;

    public int Saldo { get; set; }

    public long Versao { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset? ExcluidoEm { get; set; }
}

public sealed class ChaveIdempotenciaEstoqueRegistro
{
    public string Escopo { get; set; } = string.Empty;

    public string ChaveIdempotencia { get; set; } = string.Empty;

    public string HashRequisicao { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public short? StatusResposta { get; set; }

    public string? CabecalhosResposta { get; set; }

    public string? CorpoResposta { get; set; }

    public Guid? RecursoId { get; set; }

    public DateTimeOffset? BloqueadoAte { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset ExpiraEm { get; set; }
}
