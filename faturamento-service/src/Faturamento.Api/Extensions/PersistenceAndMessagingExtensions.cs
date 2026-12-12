using Faturamento.Api.Errors;
using Faturamento.Api.Health;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Infrastructure.HttpClients;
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
        var urlEstoque = ResolverUrlEstoque(configuracao["Services:EstoqueUrl"]);
        var credenciaisEstoque = EstoqueServiceCredentials.Criar(
            configuracao["Services:EstoqueServiceToken"],
            ambiente.IsProduction());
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
        servicos.AddScoped<IImpressaoRepository, NpgsqlImpressaoRepository>();
        servicos.AddScoped<IImpressaoAssincronaRepository, NpgsqlImpressaoAssincronaRepository>();
        servicos.AddScoped<IImprimirNotaUseCase, ImprimirNotaUseCase>();
        servicos.AddScoped<IImprimirNotaAsyncUseCase, ImprimirNotaAsyncUseCase>();
        servicos.AddScoped<IResultadoBaixaEventoHandler, NpgsqlResultadoBaixaEventoHandler>();
        servicos.AddScoped<ResultadoBaixaEventoProcessor>();
        servicos.AddScoped<NotaUseCases>();

        servicos.AddSingleton<IDatabaseReadinessProbe, DatabaseReadinessProbe>();
        servicos.AddSingleton<IRedisReadinessProbe>(_ => new RedisReadinessProbe(stringConexaoRedis));
        servicos.AddSingleton<IRabbitMqReadinessProbe, RabbitMqReadinessProbe>();

        servicos.AddHostedService<OutboxPublisherWorker>();
        servicos.AddHostedService<FaturamentoRabbitMqConsumerWorker>();

        servicos.AddSingleton<EstoqueResiliencePolicy>();
        servicos.AddSingleton(credenciaisEstoque);
        servicos
            .AddHttpClient<IEstoqueClient, EstoqueHttpClient>(cliente =>
            {
                cliente.BaseAddress = urlEstoque;
                cliente.Timeout = Timeout.InfiniteTimeSpan;
            })
            .SetHandlerLifetime(TimeSpan.FromMinutes(5));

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

    private static Uri ResolverUrlEstoque(string? valorUrlEstoque)
    {
        if (!Uri.TryCreate(valorUrlEstoque, UriKind.Absolute, out var urlEstoque) ||
            (!string.Equals(urlEstoque.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(urlEstoque.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "Services:EstoqueUrl deve ser uma URL absoluta HTTP ou HTTPS.");
        }

        return urlEstoque;
    }
}
