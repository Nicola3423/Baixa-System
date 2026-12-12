using Estoque.Api.Errors;
using Estoque.Api.Health;
using Estoque.Application.UseCases;
using Estoque.Domain.Repositories;
using Estoque.Infrastructure.Cache;
using Estoque.Infrastructure.Messaging;
using Estoque.Infrastructure.Persistence;
using Estoque.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Estoque.Api.Extensions;

internal static class PersistenceAndMessagingExtensions
{
    public static IServiceCollection AdicionarPersistenciaEMensageria(
        this IServiceCollection servicos,
        IConfiguration configuracao,
        IHostEnvironment ambiente)
    {
        var stringConexaoPostgres = configuracao.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres é obrigatório.");
        var stringConexaoRedis = configuracao["Redis:ConnectionString"]
            ?? throw new InvalidOperationException("Redis:ConnectionString é obrigatório.");
        var configuracaoRabbitMq = RabbitMqSettings.DaConfiguracao(
            configuracao,
            ambiente.IsProduction());

        servicos.AddSingleton(TimeProvider.System);
        servicos.AddSingleton(_ => DatabaseManager.Criar(stringConexaoPostgres));
        servicos.AddDbContext<EstoqueDbContext>((provedor, opcoes) =>
            opcoes.UseNpgsql(
                provedor.GetRequiredService<DatabaseManager>().FonteDados,
                postgres => postgres.CommandTimeout(5)));
        servicos.AddSingleton(_ => new RedisConnectionManager(stringConexaoRedis));

        servicos.AddSingleton(configuracaoRabbitMq);
        servicos.AddSingleton<RabbitMqConnectionManager>();
        servicos.AddSingleton<IRabbitMqPublisher>(provedor =>
            provedor.GetRequiredService<RabbitMqConnectionManager>());
        servicos.AddSingleton<IOutboxStore, NpgsqlOutboxStore>();

        servicos.AddScoped<IProdutoRepository, EfProdutoRepository>();
        servicos.AddScoped<EfEstoqueBaixaRepository>();
        servicos.AddScoped<IEstoqueBaixaRepository>(provedor =>
            provedor.GetRequiredService<EfEstoqueBaixaRepository>());
        servicos.AddScoped<IEstoqueBaixaEventoHandler, EfEstoqueBaixaEventoHandler>();
        servicos.AddScoped<BaixaEstoqueEventoProcessor>();
        servicos.AddScoped<ProdutoUseCases>();
        servicos.AddScoped<BaixaEstoqueUseCases>();

        servicos.AddSingleton<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
        servicos.AddSingleton<IRedisReadinessProbe, RedisReadinessProbe>();
        servicos.AddSingleton<IRabbitMqReadinessProbe, RabbitMqReadinessProbe>();

        servicos.AddHostedService<OutboxPublisherWorker>();
        servicos.AddHostedService<EstoqueRabbitMqConsumerWorker>();

        servicos.AddProblemDetails();
        servicos.AddExceptionHandler<GlobalExceptionHandler>();
        servicos.AddControllers()
            .ConfigureApiBehaviorOptions(opcoes =>
            {
                opcoes.InvalidModelStateResponseFactory = contexto =>
                    ApiProblemDetails.DoModelState(contexto.HttpContext, contexto.ModelState);
            });

        return servicos;
    }
}
