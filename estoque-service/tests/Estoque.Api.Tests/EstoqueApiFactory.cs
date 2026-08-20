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
using DomainErrors = Estoque.Domain.Common.Errors;

namespace Estoque.Api.Tests;

public sealed class EstoqueApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "test-issuer";
    public const string Audience = "test-audience";
    public const string Secret = "test-secret-with-at-least-thirty-two-bytes-123456";
    public const string BillingServiceToken = "test-billing-service-token-with-32-bytes-123456";
    public const string GatewayServiceToken = "test-gateway-service-token-with-32-bytes-123456";

    public FakeProdutoRepository Repository { get; } = new();
    public FakeBaixaEstoqueRepository BaixaRepository { get; } = new();
    public FakeDatabaseProbe DatabaseProbe { get; } = new();
    public FakeRedisProbe RedisProbe { get; } = new();

    public void ResetFakes()
    {
        Repository.Reset();
        BaixaRepository.Reset();
        DatabaseProbe.Reset();
        RedisProbe.Reset();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres",
            "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test");
        builder.UseSetting("Redis:ConnectionString", "127.0.0.1:1,abortConnect=false");
        builder.UseSetting("Jwt:Issuer", Issuer);
        builder.UseSetting("Jwt:Audience", Audience);
        builder.UseSetting("Jwt:Secret", Secret);
        builder.UseSetting("Jwt:ClockSkewSeconds", "0");
        builder.UseSetting("ServiceAuth:BillingToken", BillingServiceToken);
        builder.UseSetting("GATEWAY_SERVICE_TOKEN", GatewayServiceToken);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test",
                ["Redis:ConnectionString"] = "127.0.0.1:1,abortConnect=false",
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Jwt:Secret"] = Secret,
                ["Jwt:ClockSkewSeconds"] = "0",
                ["ServiceAuth:BillingToken"] = BillingServiceToken,
                ["GATEWAY_SERVICE_TOKEN"] = GatewayServiceToken,
            });
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IProdutoRepository>();
            services.RemoveAll<IEstoqueBaixaRepository>();
            services.RemoveAll<IDatabaseReadinessProbe>();
            services.RemoveAll<IRedisReadinessProbe>();
            services.AddSingleton<IProdutoRepository>(Repository);
            services.AddSingleton<IEstoqueBaixaRepository>(BaixaRepository);
            services.AddSingleton<IDatabaseReadinessProbe>(DatabaseProbe);
            services.AddSingleton<IRedisReadinessProbe>(RedisProbe);
        });
    }
}

public sealed class FakeBaixaEstoqueRepository : IEstoqueBaixaRepository
{
    public Result<BaixaEstoqueResultado>? ResultToReturn { get; set; }
    public Guid? LastOperationId { get; private set; }
    public string? LastIdempotencyKey { get; private set; }
    public IReadOnlyList<BaixaEstoqueItem>? LastItems { get; private set; }

    public void Reset()
    {
        ResultToReturn = null;
        LastOperationId = null;
        LastIdempotencyKey = null;
        LastItems = null;
    }

    public Task<Result<BaixaEstoqueResultado>> DebitBatchAsync(
        Guid operacaoId,
        string idempotencyKey,
        string requestHash,
        IReadOnlyList<BaixaEstoqueItem> itens,
        CancellationToken cancellationToken)
    {
        LastOperationId = operacaoId;
        LastIdempotencyKey = idempotencyKey;
        LastItems = itens;
        var receipt = new BaixaEstoqueResultado(
            operacaoId,
            itens.Select(item => new BaixaEstoqueItemResultado(
                item.ProdutoId,
                10 - item.Quantidade,
                2)).ToArray(),
            Replayed: false);
        return Task.FromResult(
            ResultToReturn ?? Result<BaixaEstoqueResultado>.Success(receipt));
    }
}

public sealed class FakeProdutoRepository : IProdutoRepository
{
    public Produto? CreatedProduct { get; private set; }
    public Error? CreateError { get; set; }
    public Result<Produto> GetResult { get; set; } =
        Result<Produto>.Failure(DomainErrors.ProductNotFound);
    public Result<Produto> UpdateResult { get; set; } =
        Result<Produto>.Failure(DomainErrors.ProductNotFound);
    public Result<Produto> UpdateSaldoResult { get; set; } =
        Result<Produto>.Failure(DomainErrors.ProductNotFound);
    public Result<IReadOnlyList<Produto>> ResolveResult { get; set; } =
        Result<IReadOnlyList<Produto>>.Success([]);
    public Result DeleteResult { get; set; } = Result.Failure(DomainErrors.ProductNotFound);
    public IReadOnlyCollection<Guid>? LastResolvedIds { get; private set; }

    public void Reset()
    {
        CreatedProduct = null;
        CreateError = null;
        GetResult = Result<Produto>.Failure(DomainErrors.ProductNotFound);
        UpdateResult = Result<Produto>.Failure(DomainErrors.ProductNotFound);
        UpdateSaldoResult = Result<Produto>.Failure(DomainErrors.ProductNotFound);
        ResolveResult = Result<IReadOnlyList<Produto>>.Success([]);
        DeleteResult = Result.Failure(DomainErrors.ProductNotFound);
        LastResolvedIds = null;
    }

    public Task<Result<Produto>> CreateAsync(Produto produto, CancellationToken cancellationToken)
    {
        CreatedProduct = produto;
        return Task.FromResult(CreateError is null
            ? Result<Produto>.Success(produto)
            : Result<Produto>.Failure(CreateError));
    }

    public Task<Result<Produto>> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(GetResult);

    public Task<Result<IReadOnlyList<Produto>>> ResolveActiveByIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        LastResolvedIds = ids.ToArray();
        return Task.FromResult(ResolveResult);
    }

    public Task<Result<IReadOnlyList<Produto>>> ListActiveAsync(
        ProdutoCodigo? afterCodigo,
        int take,
        CancellationToken cancellationToken) =>
        Task.FromResult(Result<IReadOnlyList<Produto>>.Success([]));

    public Task<Result<Produto>> UpdateDetailsAsync(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        long expectedVersion,
        CancellationToken cancellationToken) =>
        Task.FromResult(UpdateResult);

    public Task<Result<Produto>> UpdateSaldoAsync(
        Guid id,
        long expectedVersion,
        int quantidade,
        CancellationToken cancellationToken) =>
        Task.FromResult(UpdateSaldoResult);

    public Task<Result> SoftDeleteAsync(
        Guid id,
        long expectedVersion,
        CancellationToken cancellationToken) =>
        Task.FromResult(DeleteResult);
}

public sealed class FakeDatabaseProbe : IDatabaseReadinessProbe
{
    public bool IsReady { get; set; } = true;
    public Exception? ExceptionToThrow { get; set; }

    public void Reset()
    {
        IsReady = true;
        ExceptionToThrow = null;
    }

    public Task<bool> CheckAsync(CancellationToken cancellationToken) =>
        ExceptionToThrow is null
            ? Task.FromResult(IsReady)
            : Task.FromException<bool>(ExceptionToThrow);
}

public sealed class FakeRedisProbe : IRedisReadinessProbe
{
    public bool IsReady { get; set; } = true;
    public Exception? ExceptionToThrow { get; set; }

    public void Reset()
    {
        IsReady = true;
        ExceptionToThrow = null;
    }

    public Task<bool> CheckAsync(CancellationToken cancellationToken) =>
        ExceptionToThrow is null
            ? Task.FromResult(IsReady)
            : Task.FromException<bool>(ExceptionToThrow);
}
