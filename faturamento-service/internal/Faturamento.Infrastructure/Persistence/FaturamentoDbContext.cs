using Microsoft.EntityFrameworkCore;

namespace Faturamento.Infrastructure.Persistence;

public sealed class FaturamentoDbContext : DbContext
{
    public FaturamentoDbContext(DbContextOptions<FaturamentoDbContext> options)
        : base(options)
    {
    }

    public DbSet<NotaFiscalRecord> NotasFiscais => Set<NotaFiscalRecord>();

    public DbSet<ItemNotaRecord> ItensNotaFiscal => Set<ItemNotaRecord>();

    public DbSet<IdempotencyRecord> IdempotencyKeys => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        ConfigureModel(modelBuilder);

    public static void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>("notas_fiscais_numero_seq")
            .StartsAt(1)
            .IncrementsBy(1)
            .HasMin(1);

        modelBuilder.Entity<NotaFiscalRecord>(entity =>
        {
            entity.ToTable("notas_fiscais");
            entity.HasKey(row => row.Id).HasName("notas_fiscais_pkey");
            entity.HasAlternateKey(row => row.Numero).HasName("notas_fiscais_numero_key");
            entity.Property(row => row.Id).HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");
            entity.Property(row => row.Numero)
                .HasColumnName("numero")
                .HasDefaultValueSql("nextval('notas_fiscais_numero_seq')")
                .ValueGeneratedOnAdd();
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(10)
                .HasDefaultValue("ABERTA");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(row => row.UpdatedAt).HasColumnName("updated_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(row => row.FechadaAt).HasColumnName("fechada_at");
            entity.HasIndex(row => row.Status)
                .HasDatabaseName("idx_notas_fiscais_status_aberta")
                .HasFilter("status = 'ABERTA'");
            entity.HasMany(row => row.Itens)
                .WithOne(row => row.NotaFiscal)
                .HasForeignKey(row => row.NotaFiscalId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ItemNotaRecord>(entity =>
        {
            entity.ToTable("itens_nota_fiscal");
            entity.HasKey(row => row.Id).HasName("itens_nota_fiscal_pkey");
            entity.Property(row => row.Id).HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");
            entity.Property(row => row.NotaFiscalId).HasColumnName("nota_fiscal_id");
            entity.Property(row => row.ProdutoId).HasColumnName("produto_id");
            entity.Property(row => row.ProdutoCodigo)
                .HasColumnName("produto_codigo")
                .HasMaxLength(64);
            entity.Property(row => row.ProdutoDescricao)
                .HasColumnName("produto_descricao")
                .HasMaxLength(255);
            entity.Property(row => row.Quantidade).HasColumnName("quantidade");
            entity.Property(row => row.CreatedAt).HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.HasIndex(row => row.NotaFiscalId)
                .HasDatabaseName("idx_itens_nota_fiscal_nota_id");
            entity.HasIndex(row => row.ProdutoId)
                .HasDatabaseName("idx_itens_nota_fiscal_produto_id");
        });

        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("idempotency_keys");
            entity.HasKey(row => new { row.Scope, row.IdempotencyKey })
                .HasName("idempotency_keys_pkey");
            entity.Property(row => row.Scope).HasColumnName("scope").HasMaxLength(100);
            entity.Property(row => row.IdempotencyKey).HasColumnName("idempotency_key")
                .HasMaxLength(255);
            entity.Property(row => row.Status).HasColumnName("status").HasMaxLength(16)
                .HasDefaultValue("PROCESSING");
            entity.Property(row => row.ResourceId).HasColumnName("resource_id");
            entity.Property(row => row.LockedUntil).HasColumnName("locked_until");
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
                .HasDatabaseName("ux_idempotency_keys_processing_resource")
                .IsUnique()
                .HasFilter("status = 'PROCESSING' AND resource_id IS NOT NULL");
        });
    }
}

public sealed class NotaFiscalRecord
{
    public Guid Id { get; set; }

    public long Numero { get; set; }

    public string Status { get; set; } = "ABERTA";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? FechadaAt { get; set; }

    public List<ItemNotaRecord> Itens { get; } = [];
}

public sealed class ItemNotaRecord
{
    public Guid Id { get; set; }

    public Guid NotaFiscalId { get; set; }

    public Guid ProdutoId { get; set; }

    public string ProdutoCodigo { get; set; } = string.Empty;

    public string ProdutoDescricao { get; set; } = string.Empty;

    public int Quantidade { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public NotaFiscalRecord? NotaFiscal { get; set; }
}

public sealed class IdempotencyRecord
{
    public string Scope { get; set; } = string.Empty;

    public string IdempotencyKey { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public Guid? ResourceId { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}
