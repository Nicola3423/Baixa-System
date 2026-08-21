using Microsoft.EntityFrameworkCore;

namespace Estoque.Infrastructure.Persistence;

public sealed class EstoqueDbContext : DbContext
{
    public EstoqueDbContext(DbContextOptions<EstoqueDbContext> options)
        : base(options)
    {
    }

    public DbSet<ProdutoRecord> Produtos => Set<ProdutoRecord>();

    public DbSet<EstoqueIdempotencyRecord> IdempotencyKeys =>
        Set<EstoqueIdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        ConfigureModel(modelBuilder);

    public static void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProdutoRecord>(entity =>
        {
            entity.ToTable("produtos", table =>
            {
                table.HasCheckConstraint(
                    "ck_produtos_codigo_not_blank",
                    "btrim(codigo) <> ''");
                table.HasCheckConstraint(
                    "ck_produtos_descricao_not_blank",
                    "btrim(descricao) <> ''");
                table.HasCheckConstraint("ck_produtos_saldo_non_negative", "saldo >= 0");
                table.HasCheckConstraint("ck_produtos_version_positive", "version > 0");
                table.HasCheckConstraint(
                    "ck_produtos_deleted_at",
                    "deleted_at IS NULL OR deleted_at >= created_at");
            });
            entity.HasKey(row => row.Id).HasName("produtos_pkey");
            entity.Property(row => row.Id).HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");
            entity.Property(row => row.Codigo).HasColumnName("codigo").HasMaxLength(64)
                .IsRequired();
            entity.Property(row => row.Descricao).HasColumnName("descricao").HasMaxLength(255)
                .IsRequired();
            entity.Property(row => row.Saldo).HasColumnName("saldo").HasDefaultValue(0);
            entity.Property(row => row.Version).HasColumnName("version")
                .HasDefaultValue(1L)
                .IsConcurrencyToken();
            entity.Property(row => row.CreatedAt).HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(row => row.DeletedAt).HasColumnName("deleted_at")
                .HasComment(
                    "Soft delete: produtos removidos permanecem armazenados e nao participam dos indices de ativos.");
            entity.HasIndex(row => row.Codigo)
                .HasDatabaseName("ux_produtos_codigo_ativos_covering")
                .IsUnique()
                .HasFilter("deleted_at IS NULL")
                .IncludeProperties(row => new
                {
                    row.Id,
                    row.Descricao,
                    row.Saldo,
                    row.Version,
                    row.CreatedAt,
                    row.UpdatedAt,
                });
            entity.HasQueryFilter(row => row.DeletedAt == null);
        });

        modelBuilder.Entity<EstoqueIdempotencyRecord>(entity =>
        {
            entity.ToTable("idempotency_keys", table =>
            {
                table.HasCheckConstraint(
                    "ck_idempotency_keys_scope_not_blank",
                    "btrim(scope) <> ''");
                table.HasCheckConstraint(
                    "ck_idempotency_keys_key_not_blank",
                    "btrim(idempotency_key) <> ''");
                table.HasCheckConstraint(
                    "ck_idempotency_keys_request_hash",
                    "request_hash ~ '^[[:xdigit:]]{64}$'");
                table.HasCheckConstraint(
                    "ck_idempotency_keys_status",
                    "status IN ('PROCESSING', 'COMPLETED', 'FAILED')");
                table.HasCheckConstraint(
                    "ck_idempotency_keys_response_status",
                    "response_status IS NULL OR response_status BETWEEN 100 AND 599");
                table.HasCheckConstraint(
                    "ck_idempotency_keys_completed_response",
                    "status <> 'COMPLETED' OR response_status IS NOT NULL");
                table.HasCheckConstraint(
                    "ck_idempotency_keys_expiration",
                    "expires_at > created_at");
            });
            entity.HasKey(row => new { row.Scope, row.IdempotencyKey })
                .HasName("idempotency_keys_pkey");
            entity.Property(row => row.Scope).HasColumnName("scope").HasMaxLength(100)
                .IsRequired();
            entity.Property(row => row.IdempotencyKey).HasColumnName("idempotency_key")
                .HasMaxLength(255)
                .IsRequired();
            entity.Property(row => row.RequestHash).HasColumnName("request_hash")
                .HasMaxLength(64)
                .IsRequired();
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(16)
                .HasDefaultValue("PROCESSING")
                .IsRequired();
            entity.Property(row => row.ResponseStatus).HasColumnName("response_status");
            entity.Property(row => row.ResponseHeaders).HasColumnName("response_headers")
                .HasColumnType("jsonb");
            entity.Property(row => row.ResponseBody).HasColumnName("response_body")
                .HasColumnType("jsonb");
            entity.Property(row => row.ResourceId).HasColumnName("resource_id");
            entity.Property(row => row.LockedUntil).HasColumnName("locked_until");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(row => row.ExpiresAt).HasColumnName("expires_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP + INTERVAL '24 hours'");
            entity.HasIndex(row => row.ExpiresAt)
                .HasDatabaseName("idx_idempotency_keys_expires_at");
            entity.HasIndex(row => row.LockedUntil)
                .HasDatabaseName("idx_idempotency_keys_processing_locked_until")
                .HasFilter("status = 'PROCESSING'");
            entity.HasIndex(row => new { row.Scope, row.ResourceId })
                .HasDatabaseName("ux_idempotency_keys_scope_resource_active")
                .IsUnique()
                .HasFilter(
                    "resource_id IS NOT NULL AND status IN ('PROCESSING', 'COMPLETED')");
        });
    }
}

public sealed class ProdutoRecord
{
    public Guid Id { get; set; }

    public string Codigo { get; set; } = string.Empty;

    public string Descricao { get; set; } = string.Empty;

    public int Saldo { get; set; }

    public long Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class EstoqueIdempotencyRecord
{
    public string Scope { get; set; } = string.Empty;

    public string IdempotencyKey { get; set; } = string.Empty;

    public string RequestHash { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public short? ResponseStatus { get; set; }

    public string? ResponseHeaders { get; set; }

    public string? ResponseBody { get; set; }

    public Guid? ResourceId { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}
