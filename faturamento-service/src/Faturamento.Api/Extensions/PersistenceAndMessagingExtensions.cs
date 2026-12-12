using Faturamento.Api.Errors;
using Faturamento.Api.Health;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Infrastructure.Messaging;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Faturamento.Api.Extensions;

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
        servicos.AddDbContext<FaturamentoDbContext>((provedor, opcoes) =>
            opcoes.UseNpgsql(
                provedor.GetRequiredService<DatabaseManager>().FonteDados,
                postgres => postgres.CommandTimeout(5)));

        servicos.AddSingleton(configuracaoRabbitMq);
        servicos.AddSingleton<RabbitMqConnectionManager>();
        servicos.AddSingleton<IRabbitMqPublisher>(provedor =>
            provedor.GetRequiredService<RabbitMqConnectionManager>());
        servicos.AddSingleton<IOutboxStore, NpgsqlOutboxStore>();

        servicos.AddScoped<INotaRepository, EfNotaRepository>();
        servicos.AddScoped<IProdutoCatalogoRepository, EfProdutoCatalogoRepository>();
        servicos.AddScoped<IImpressaoAssincronaRepository, NpgsqlImpressaoAssincronaRepository>();
        servicos.AddScoped<IImprimirNotaAsyncUseCase, ImprimirNotaAsyncUseCase>();
        servicos.AddScoped<IResultadoBaixaEventoHandler, NpgsqlResultadoBaixaEventoHandler>();
        servicos.AddScoped<ResultadoBaixaEventoProcessor>();
        servicos.AddScoped<IProdutoCatalogoEventoHandler, NpgsqlProdutoCatalogoEventoHandler>();
        servicos.AddScoped<ProdutoCatalogoEventoProcessor>();
        servicos.AddScoped<NotaUseCases>();

        servicos.AddSingleton<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
        servicos.AddSingleton<IRedisReadinessProbe>(_ => new RedisReadinessProbe(stringConexaoRedis));
        servicos.AddSingleton<IRabbitMqReadinessProbe, RabbitMqReadinessProbe>();

        servicos.AddHostedService<OutboxPublisherWorker>();
        servicos.AddHostedService<FaturamentoRabbitMqConsumerWorker>();
        servicos.AddHostedService<ProdutoCatalogoRabbitMqConsumerWorker>();

        servicos.AddProblemDetails();
        servicos.AddExceptionHandler<GlobalExceptionHandler>();
        servicos
            .AddControllers()
            .ConfigureApiBehaviorOptions(opcoes =>
            {
                opcoes.InvalidModelStateResponseFactory = contexto =>
                    ApiProblemDetails.DoModelState(contexto.HttpContext, contexto.ModelState);
            });

        return servicos;
    }
}
