using Estoque.Api.Health;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Estoque.Api.Tests;

public sealed class EstoqueApiFactory : WebApplicationFactory<Program>
{
    public const string Emissor = "test-issuer";
    public const string Audiencia = "test-audience";
    public const string Segredo = "test-secret-with-at-least-thirty-two-bytes-123456";
    public const string TokenServicoFaturamento = "test-billing-service-token-with-32-bytes-123456";
    public const string TokenServicoGateway = "test-gateway-service-token-with-32-bytes-123456";

    public RepositorioProdutoFalso Repositorio { get; } = new();
    public RepositorioBaixaEstoqueFalso RepositorioBaixa { get; } = new();
    public SondaBancoFalsa SondaBanco { get; } = new();
    public SondaRedisFalsa SondaRedis { get; } = new();
    public SondaRabbitMqFalsa SondaRabbitMq { get; } = new();

    public void ReiniciarFalsos()
    {
        Repositorio.Reiniciar();
        RepositorioBaixa.Reiniciar();
        SondaBanco.Reiniciar();
        SondaRedis.Reiniciar();
        SondaRabbitMq.Reiniciar();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres",
            "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test");
        builder.UseSetting("Redis:ConnectionString", "127.0.0.1:1,abortConnect=false");
        builder.UseSetting("RabbitMq:Enabled", "false");
        builder.UseSetting("Jwt:Issuer", Emissor);
        builder.UseSetting("Jwt:Audience", Audiencia);
        builder.UseSetting("Jwt:Secret", Segredo);
        builder.UseSetting("Jwt:ClockSkewSeconds", "0");
        builder.UseSetting("ServiceAuth:BillingToken", TokenServicoFaturamento);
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
                ["ServiceAuth:BillingToken"] = TokenServicoFaturamento,
                ["GATEWAY_SERVICE_TOKEN"] = TokenServicoGateway,
            });
        });
        builder.ConfigureTestServices(servicos =>
        {
            servicos.RemoveAll<IProdutoRepository>();
            servicos.RemoveAll<IEstoqueBaixaRepository>();
            servicos.RemoveAll<IDatabaseReadinessProbe>();
            servicos.RemoveAll<IRedisReadinessProbe>();
            servicos.RemoveAll<IRabbitMqReadinessProbe>();
            servicos.AddSingleton<IProdutoRepository>(Repositorio);
            servicos.AddSingleton<IEstoqueBaixaRepository>(RepositorioBaixa);
            servicos.AddSingleton<IDatabaseReadinessProbe>(SondaBanco);
            servicos.AddSingleton<IRedisReadinessProbe>(SondaRedis);
            servicos.AddSingleton<IRabbitMqReadinessProbe>(SondaRabbitMq);
        });
    }
}

public sealed class RepositorioBaixaEstoqueFalso : IEstoqueBaixaRepository
{
    public Resultado<BaixaEstoqueResultado>? ResultadoRetornar { get; set; }
    public Guid? UltimoIdOperacao { get; private set; }
    public string? UltimaChaveIdempotencia { get; private set; }
    public IReadOnlyList<BaixaEstoqueItem>? UltimosItens { get; private set; }

    public void Reiniciar()
    {
        ResultadoRetornar = null;
        UltimoIdOperacao = null;
        UltimaChaveIdempotencia = null;
        UltimosItens = null;
    }

    public Task<Resultado<BaixaEstoqueResultado>> BaixarEmLoteAsync(
        Guid operacaoId,
        string chaveIdempotencia,
        string hashRequisicao,
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken)
    {
        UltimoIdOperacao = operacaoId;
        UltimaChaveIdempotencia = chaveIdempotencia;
        UltimosItens = itens;
        var comprovante = new BaixaEstoqueResultado(
            operacaoId,
            itens.Select(item => new BaixaEstoqueItemResultado(
                item.ProdutoId,
                10 - item.Quantidade,
                2)).ToArray(),
            Reexecutado: false);
        return Task.FromResult(
            ResultadoRetornar ?? Resultado<BaixaEstoqueResultado>.Sucesso(comprovante));
    }
}

public sealed class RepositorioProdutoFalso : IProdutoRepository
{
    public Produto? ProdutoCriado { get; private set; }
    public Erro? ErroCriacao { get; set; }
    public Resultado<Produto> ResultadoBusca { get; set; } =
        Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado);
    public Resultado<Produto> ResultadoAtualizacao { get; set; } =
        Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado);
    public Resultado<Produto> ResultadoAtualizacaoSaldo { get; set; } =
        Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado);
    public Resultado<IReadOnlyList<Produto>> ResultadoResolucao { get; set; } =
        Resultado<IReadOnlyList<Produto>>.Sucesso([]);
    public Resultado ResultadoExclusao { get; set; } = Resultado.Falha(ErrosDominio.ProdutoNaoEncontrado);
    public IReadOnlyCollection<Guid>? UltimosIdsResolvidos { get; private set; }

    public void Reiniciar()
    {
        ProdutoCriado = null;
        ErroCriacao = null;
        ResultadoBusca = Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado);
        ResultadoAtualizacao = Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado);
        ResultadoAtualizacaoSaldo = Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado);
        ResultadoResolucao = Resultado<IReadOnlyList<Produto>>.Sucesso([]);
        ResultadoExclusao = Resultado.Falha(ErrosDominio.ProdutoNaoEncontrado);
        UltimosIdsResolvidos = null;
    }

    public Task<Resultado<Produto>> CriarAsync(Produto produto, CancellationToken cancellationToken)
    {
        ProdutoCriado = produto;
        return Task.FromResult(ErroCriacao is null
            ? Resultado<Produto>.Sucesso(produto)
            : Resultado<Produto>.Falha(ErroCriacao));
    }

    public Task<Resultado<Produto>> ObterPorIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(ResultadoBusca);

    public Task<Resultado<IReadOnlyList<Produto>>> ResolverAtivosPorIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        UltimosIdsResolvidos = ids.ToArray();
        return Task.FromResult(ResultadoResolucao);
    }

    public Task<Resultado<IReadOnlyList<Produto>>> ListarAtivosAsync(
        ProdutoCodigo? aposCodigo,
        int quantidade,
        CancellationToken cancellationToken) =>
        Task.FromResult(Resultado<IReadOnlyList<Produto>>.Sucesso([]));

    public Task<Resultado<Produto>> AtualizarDetalhesAsync(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        long versaoEsperada,
        CancellationToken cancellationToken) =>
        Task.FromResult(ResultadoAtualizacao);

    public Task<Resultado<Produto>> AtualizarSaldoAsync(
        Guid id,
        long versaoEsperada,
        int quantidade,
        CancellationToken cancellationToken) =>
        Task.FromResult(ResultadoAtualizacaoSaldo);

    public Task<Resultado> ExcluirLogicamenteAsync(
        Guid id,
        long versaoEsperada,
        CancellationToken cancellationToken) =>
        Task.FromResult(ResultadoExclusao);
}

public sealed class SondaBancoFalsa : IDatabaseReadinessProbe
{
    public bool EstaPronto { get; set; } = true;
    public Exception? ExcecaoLancar { get; set; }

    public void Reiniciar()
    {
        EstaPronto = true;
        ExcecaoLancar = null;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        ExcecaoLancar is null
            ? Task.FromResult(EstaPronto)
            : Task.FromException<bool>(ExcecaoLancar);
}

public sealed class SondaRedisFalsa : IRedisReadinessProbe
{
    public bool EstaPronto { get; set; } = true;
    public Exception? ExcecaoLancar { get; set; }

    public void Reiniciar()
    {
        EstaPronto = true;
        ExcecaoLancar = null;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        ExcecaoLancar is null
            ? Task.FromResult(EstaPronto)
            : Task.FromException<bool>(ExcecaoLancar);
}

public sealed class SondaRabbitMqFalsa : IRabbitMqReadinessProbe
{
    public bool EstaPronto { get; set; } = true;
    public Exception? ExcecaoLancar { get; set; }

    public void Reiniciar()
    {
        EstaPronto = true;
        ExcecaoLancar = null;
    }

    public Task<bool> VerificarAsync(CancellationToken cancellationToken) =>
        ExcecaoLancar is null
            ? Task.FromResult(EstaPronto)
            : Task.FromException<bool>(ExcecaoLancar);
}
