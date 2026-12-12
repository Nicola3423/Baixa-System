using Faturamento.Infrastructure.Persistence.Configurations;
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

    public DbSet<OutboxMensagemFaturamentoRegistro> OutboxMensagens =>
        Set<OutboxMensagemFaturamentoRegistro>();

    public DbSet<InboxMensagemFaturamentoRegistro> InboxMensagens =>
        Set<InboxMensagemFaturamentoRegistro>();

    public DbSet<ProdutoCatalogoRegistro> ProdutosCatalogo =>
        Set<ProdutoCatalogoRegistro>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        ConfigurarModelo(modelBuilder);

    public static void ConfigurarModelo(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>("notas_fiscais_numero_seq")
            .StartsAt(1)
            .IncrementsBy(1)
            .HasMin(1);

        modelBuilder.ApplyConfiguration(new NotaFiscalConfiguration());
        modelBuilder.ApplyConfiguration(new ItemNotaConfiguration());
        modelBuilder.ApplyConfiguration(new ChaveIdempotenciaConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMensagemFaturamentoConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMensagemFaturamentoConfiguration());
        modelBuilder.ApplyConfiguration(new ProdutoCatalogoConfiguration());
    }
}
