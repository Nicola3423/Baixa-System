using Microsoft.EntityFrameworkCore;

namespace Faturamento.Infrastructure.Persistence;

public sealed class FaturamentoDbContext : DbContext
{
    public FaturamentoDbContext(DbContextOptions<FaturamentoDbContext> options)
        : base(options)
    {
    }

    public DbSet<NotaFiscalRegistro> NotasFiscais => Set<NotaFiscalRegistro>();

    public DbSet<ItemNotaRegistro> ItensNotaFiscal => Set<ItemNotaRegistro>();

    public DbSet<ChaveIdempotenciaRegistro> ChavesIdempotencia => Set<ChaveIdempotenciaRegistro>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        ConfigurarModelo(modelBuilder);

    public static void ConfigurarModelo(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>("notas_fiscais_numero_seq")
            .StartsAt(1)
            .IncrementsBy(1)
            .HasMin(1);

        modelBuilder.Entity<NotaFiscalRegistro>(entidade =>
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
        });

        modelBuilder.Entity<ItemNotaRegistro>(entidade =>
        {
            entidade.ToTable("itens_nota_fiscal");
            entidade.HasKey(linha => linha.Id).HasName("itens_nota_fiscal_pkey");
            entidade.Property(linha => linha.Id).HasColumnName("id")
                .HasDefaultValueSql("gen_random_uuid()");
            entidade.Property(linha => linha.NotaFiscalId).HasColumnName("nota_fiscal_id");
            entidade.Property(linha => linha.ProdutoId).HasColumnName("produto_id");
            entidade.Property(linha => linha.ProdutoCodigo)
                .HasColumnName("produto_codigo")
                .HasMaxLength(64);
            entidade.Property(linha => linha.ProdutoDescricao)
                .HasColumnName("produto_descricao")
                .HasMaxLength(255);
            entidade.Property(linha => linha.Quantidade).HasColumnName("quantidade");
            entidade.Property(linha => linha.CriadoEm).HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
            entidade.HasIndex(linha => linha.NotaFiscalId)
                .HasDatabaseName("idx_itens_nota_fiscal_nota_id");
            entidade.HasIndex(linha => linha.ProdutoId)
                .HasDatabaseName("idx_itens_nota_fiscal_produto_id");
        });

        modelBuilder.Entity<ChaveIdempotenciaRegistro>(entidade =>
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
        });
    }
}

public sealed class NotaFiscalRegistro
{
    public Guid Id { get; set; }

    public long Numero { get; set; }

    public string Status { get; set; } = "ABERTA";

    public DateTimeOffset CriadoEm { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset? FechadaEm { get; set; }

    public List<ItemNotaRegistro> Itens { get; } = [];
}

public sealed class ItemNotaRegistro
{
    public Guid Id { get; set; }

    public Guid NotaFiscalId { get; set; }

    public Guid ProdutoId { get; set; }

    public string ProdutoCodigo { get; set; } = string.Empty;

    public string ProdutoDescricao { get; set; } = string.Empty;

    public int Quantidade { get; set; }

    public DateTimeOffset CriadoEm { get; set; }

    public NotaFiscalRegistro? NotaFiscal { get; set; }
}

public sealed class ChaveIdempotenciaRegistro
{
    public string Escopo { get; set; } = string.Empty;

    public string ChaveIdempotencia { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public Guid? RecursoId { get; set; }

    public DateTimeOffset? BloqueadoAte { get; set; }

    public DateTimeOffset AtualizadoEm { get; set; }

    public DateTimeOffset ExpiraEm { get; set; }
}
