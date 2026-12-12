using Faturamento.Api.Health;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Faturamento.Api.Tests;

public sealed class FaturamentoApiFactory : WebApplicationFactory<Program>
{
    public const string Emissor = "test-issuer";
    public const string Audiencia = "test-audience";
    public const string Segredo = "test-secret-with-at-least-thirty-two-bytes-123456";
    public const string TokenServicoEstoque = "test-estoque-service-token-with-32-bytes-123456";
    public const string TokenServicoGateway = "test-gateway-service-token-with-32-bytes-123456";

    public CasoUsoImpressaoFake CasoUsoImpressao { get; } = new();
    public CasoUsoImpressaoAsyncFake CasoUsoImpressaoAsync { get; } = new();
    public RepositorioNotaFake RepositorioNota { get; } = new();
    public EstoqueClientFake EstoqueClient { get; } = new();
    public SondaBancoFake SondaBanco { get; } = new();
    public SondaRedisFake SondaRedis { get; } = new();
    public SondaRabbitMqFake SondaRabbitMq { get; } = new();

    public void ReiniciarFakes()
    {
        CasoUsoImpressao.Reiniciar();
        CasoUsoImpressaoAsync.Reiniciar();
        RepositorioNota.Reiniciar();
        EstoqueClient.Reiniciar();
        SondaBanco.Reiniciar();
        SondaRedis.Reiniciar();
        SondaRabbitMq.Reiniciar();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting(
            "ConnectionStrings:Postgres",
            "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test");
        builder.UseSetting("Redis:ConnectionString", "127.0.0.1:1,abortConnect=false");
        builder.UseSetting("RabbitMq:Enabled", "false");
        builder.UseSetting("Jwt:Issuer", Emissor);
        builder.UseSetting("Jwt:Audience", Audiencia);
        builder.UseSetting("Jwt:Secret", Segredo);
        builder.UseSetting("Jwt:ClockSkewSeconds", "0");
        builder.UseSetting("Services:EstoqueUrl", "http://127.0.0.1:1");
        builder.UseSetting("Services:EstoqueServiceToken", TokenServicoEstoque);
        builder.UseSetting("GATEWAY_SERVICE_TOKEN", TokenServicoGateway);
        builder.ConfigureAppConfiguration((_, configuracao) =>
        {
            configuracao.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test",
                ["Redis:ConnectionString"] = "127.0.0.1:1,abortConnect=false",
                ["RabbitMq:Enabled"] = "false",
                ["Jwt:Issuer"] = Emissor,
                ["Jwt:Audience"] = Audiencia,
                ["Jwt:Secret"] = Segredo,
                ["Jwt:ClockSkewSeconds"] = "0",
                ["Services:EstoqueUrl"] = "http://127.0.0.1:1",
                ["Services:EstoqueServiceToken"] = TokenServicoEstoque,
                ["GATEWAY_SERVICE_TOKEN"] = TokenServicoGateway,
            });
        });
        builder.ConfigureTestServices(servicos =>
        {
            servicos.RemoveAll<IImprimirNotaUseCase>();
            servicos.RemoveAll<IImprimirNotaAsyncUseCase>();
            servicos.RemoveAll<INotaRepository>();
            servicos.RemoveAll<IEstoqueClient>();
            servicos.RemoveAll<IDatabaseReadinessProbe>();
            servicos.RemoveAll<IRedisReadinessProbe>();
            servicos.RemoveAll<IRabbitMqReadinessProbe>();
            servicos.AddSingleton<IImprimirNotaUseCase>(CasoUsoImpressao);
            servicos.AddSingleton<IImprimirNotaAsyncUseCase>(CasoUsoImpressaoAsync);
            servicos.AddSingleton<INotaRepository>(RepositorioNota);
            servicos.AddSingleton<IEstoqueClient>(EstoqueClient);
            servicos.AddSingleton<IDatabaseReadinessProbe>(SondaBanco);
            servicos.AddSingleton<IRedisReadinessProbe>(SondaRedis);
            servicos.AddSingleton<IRabbitMqReadinessProbe>(SondaRabbitMq);
        });
    }
}

public sealed class EstoqueClientFake : IEstoqueClient
{
    public int ChamadasResolver { get; private set; }
    public IReadOnlyCollection<Guid>? UltimosIdsResolvidos { get; private set; }
    public string? UltimoCorrelationId { get; private set; }
    public string? UltimaAutorizacao { get; private set; }
    public Resultado<IReadOnlyList<ProdutoSnapshot>>? ResultadoRetorno { get; set; }

    public void Reiniciar()
    {
        ChamadasResolver = 0;
        UltimosIdsResolvidos = null;
        UltimoCorrelationId = null;
        UltimaAutorizacao = null;
        ResultadoRetorno = null;
    }

    public Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        ChamadasResolver++;
        UltimosIdsResolvidos = produtoIds.ToArray();
        UltimoCorrelationId = correlationId;
        UltimaAutorizacao = autorizacao;
        var resultado = ResultadoRetorno ?? Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso(
            produtoIds.Select((id, indice) => new ProdutoSnapshot(
                id,
                $"SKU-AUTH-{indice + 1}",
                $"Produto autoritativo {indice + 1}")).ToArray());
        return Task.FromResult(resultado);
    }

    public Task<Resultado> BaixarAsync(
        BaixaEstoqueRequest requisicao,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado.Sucesso());
}

public sealed class RepositorioNotaFake : INotaRepository
{
    private static readonly DateTimeOffset Agora =
        new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    public Resultado<NotaFiscal> ResultadoConsulta { get; set; } =
        Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);
    public Resultado<IReadOnlyList<NotaFiscal>> ResultadoListagem { get; set; } =
        Resultado<IReadOnlyList<NotaFiscal>>.Sucesso([]);
    public Resultado<NotaFiscal>? ResultadoMutacao { get; set; }
    public Resultado ResultadoExclusao { get; set; } = Resultado.Sucesso();
    public IReadOnlyList<ItemNota>? UltimosItens { get; private set; }
    public long? UltimoAntesDoNumero { get; private set; }
    public int? UltimaQuantidade { get; private set; }

    public void Reiniciar()
    {
        ResultadoConsulta = Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);
        ResultadoListagem = Resultado<IReadOnlyList<NotaFiscal>>.Sucesso([]);
        ResultadoMutacao = null;
        ResultadoExclusao = Resultado.Sucesso();
        UltimosItens = null;
        UltimoAntesDoNumero = null;
        UltimaQuantidade = null;
    }

    public Task<Resultado<NotaFiscal>> CriarAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken)
    {
        UltimosItens = itens;
        return Task.FromResult(ResultadoMutacao ?? CriarNota(id, 101, itens, agora));
    }

    public Task<Resultado<NotaFiscal>> ObterPorIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(ResultadoConsulta);

    public Task<Resultado<IReadOnlyList<NotaFiscal>>> ListarAsync(
        long? antesDoNumero,
        int quantidade,
        CancellationToken cancellationToken)
    {
        UltimoAntesDoNumero = antesDoNumero;
        UltimaQuantidade = quantidade;
        return Task.FromResult(ResultadoListagem);
    }

    public Task<Resultado<NotaFiscal>> SubstituirItensAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken)
    {
        UltimosItens = itens;
        return Task.FromResult(ResultadoMutacao ?? CriarNota(id, 101, itens, agora));
    }

    public Task<Resultado> ExcluirAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(ResultadoExclusao);

    public static Resultado<NotaFiscal> CriarNota(
        Guid? id = null,
        long numero = 101,
        IReadOnlyList<ItemNota>? itens = null,
        DateTimeOffset? agora = null)
    {
        var notaId = id ?? Guid.NewGuid();
        var criadoEm = agora ?? Agora;
        var itensNota = itens ??
        [
            ItemNota.Restaurar(
                Guid.NewGuid(),
                notaId,
                Guid.NewGuid(),
                "SKU-1",
                "Produto 1",
                2,
                criadoEm).Valor!,
        ];
        return NotaFiscal.Restaurar(
            notaId,
            numero,
            StatusNF.Aberta,
            itensNota,
            criadoEm,
            criadoEm,
            null);
    }
}

public sealed class CasoUsoImpressaoFake : IImprimirNotaUseCase
{
    private static readonly DateTimeOffset FechadaEm =
        new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    public int ContagemChamadas { get; private set; }
    public Guid? NotaId { get; private set; }
    public string? ChaveIdempotencia { get; private set; }
    public string? CorrelationId { get; private set; }
    public string? Autorizacao { get; private set; }
    public Resultado<ImprimirNotaResultado> Resultado { get; set; } = Sucesso();

    public void Reiniciar()
    {
        ContagemChamadas = 0;
        NotaId = null;
        ChaveIdempotencia = null;
        CorrelationId = null;
        Autorizacao = null;
        Resultado = Sucesso();
    }

    public Task<Resultado<ImprimirNotaResultado>> ExecutarAsync(
        Guid notaId,
        string? chaveIdempotencia,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        ContagemChamadas++;
        NotaId = notaId;
        ChaveIdempotencia = chaveIdempotencia;
        CorrelationId = correlationId;
        Autorizacao = autorizacao;
        return Task.FromResult(Resultado);
    }

    public static Resultado<ImprimirNotaResultado> Sucesso(bool reexecutado = false) =>
        Resultado<ImprimirNotaResultado>.Sucesso(new ImprimirNotaResultado(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            42,
            StatusNF.Fechada,
            FechadaEm,
            reexecutado));
}

public sealed class SondaBancoFake : IDatabaseReadinessProbe
{
    public bool EstaPronto { get; set; } = true;
    public Exception? ExcecaoALancar { get; set; }

    public void Reiniciar()
    {
        EstaPronto = true;
        ExcecaoALancar = null;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        ExcecaoALancar is null
            ? Task.FromResult(EstaPronto)
            : Task.FromException<bool>(ExcecaoALancar);
}

public sealed class SondaRedisFake : IRedisReadinessProbe
{
    public bool EstaPronto { get; set; } = true;
    public Exception? ExcecaoALancar { get; set; }

    public void Reiniciar()
    {
        EstaPronto = true;
        ExcecaoALancar = null;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        ExcecaoALancar is null
            ? Task.FromResult(EstaPronto)
            : Task.FromException<bool>(ExcecaoALancar);
}

public sealed class SondaRabbitMqFake : IRabbitMqReadinessProbe
{
    public bool EstaPronto { get; set; } = true;
    public Exception? ExcecaoALancar { get; set; }

    public void Reiniciar()
    {
        EstaPronto = true;
        ExcecaoALancar = null;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        ExcecaoALancar is null
            ? Task.FromResult(EstaPronto)
            : Task.FromException<bool>(ExcecaoALancar);
}

public sealed class CasoUsoImpressaoAsyncFake : IImprimirNotaAsyncUseCase
{
    public int ContagemChamadas { get; private set; }
    public Guid? NotaId { get; private set; }
    public string? ChaveIdempotencia { get; private set; }
    public string? CorrelationId { get; private set; }
    public Resultado<ImprimirNotaAsyncResultado> Resultado { get; set; } = Aceito();

    public void Reiniciar()
    {
        ContagemChamadas = 0;
        NotaId = null;
        ChaveIdempotencia = null;
        CorrelationId = null;
        Resultado = Aceito();
    }

    public Task<Resultado<ImprimirNotaAsyncResultado>> ExecutarAsync(
        Guid notaId,
        string? chaveIdempotencia,
        string correlationId,
        CancellationToken cancellationToken)
    {
        ContagemChamadas++;
        NotaId = notaId;
        ChaveIdempotencia = chaveIdempotencia;
        CorrelationId = correlationId;
        return Task.FromResult(Resultado);
    }

    public static Resultado<ImprimirNotaAsyncResultado> Aceito(bool reexecutado = false) =>
        Resultado<ImprimirNotaAsyncResultado>.Sucesso(new ImprimirNotaAsyncResultado(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            42,
            "PROCESSANDO",
            null,
            "corr-async-test",
            reexecutado));
}
