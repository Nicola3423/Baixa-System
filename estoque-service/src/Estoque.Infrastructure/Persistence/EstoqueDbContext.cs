using Estoque.Infrastructure.Persistence.Configurations;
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

    public DbSet<OutboxMensagemEstoqueRegistro> OutboxMensagens =>
        Set<OutboxMensagemEstoqueRegistro>();

    public DbSet<InboxMensagemEstoqueRegistro> InboxMensagens =>
        Set<InboxMensagemEstoqueRegistro>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        ConfigurarModelo(modelBuilder);

    public static void ConfigurarModelo(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new ProdutoConfiguration());
        modelBuilder.ApplyConfiguration(new ChaveIdempotenciaEstoqueConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMensagemEstoqueConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMensagemEstoqueConfiguration());
    }
}
