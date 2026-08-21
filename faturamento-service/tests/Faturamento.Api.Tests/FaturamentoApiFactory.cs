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
    public const string Issuer = "test-issuer";
    public const string Audience = "test-audience";
    public const string Secret = "test-secret-with-at-least-thirty-two-bytes-123456";
    public const string EstoqueServiceToken = "test-estoque-service-token-with-32-bytes-123456";
    public const string GatewayServiceToken = "test-gateway-service-token-with-32-bytes-123456";

    public FakeImprimirNotaUseCase UseCase { get; } = new();
    public FakeNotaRepository NotaRepository { get; } = new();
    public FakeEstoqueClient EstoqueClient { get; } = new();
    public FakeDatabaseProbe DatabaseProbe { get; } = new();
    public FakeRedisProbe RedisProbe { get; } = new();

    public void ResetFakes()
    {
        UseCase.Reset();
        NotaRepository.Reset();
        EstoqueClient.Reset();
        DatabaseProbe.Reset();
        RedisProbe.Reset();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting(
            "ConnectionStrings:Postgres",
            "Host=127.0.0.1;Port=1;Database=test;Username=test;Password=test");
        builder.UseSetting("Redis:ConnectionString", "127.0.0.1:1,abortConnect=false");
        builder.UseSetting("Jwt:Issuer", Issuer);
        builder.UseSetting("Jwt:Audience", Audience);
        builder.UseSetting("Jwt:Secret", Secret);
        builder.UseSetting("Jwt:ClockSkewSeconds", "0");
        builder.UseSetting("Services:EstoqueUrl", "http://127.0.0.1:1");
        builder.UseSetting("Services:EstoqueServiceToken", EstoqueServiceToken);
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
                ["Services:EstoqueUrl"] = "http://127.0.0.1:1",
                ["Services:EstoqueServiceToken"] = EstoqueServiceToken,
                ["GATEWAY_SERVICE_TOKEN"] = GatewayServiceToken,
            });
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IImprimirNotaUseCase>();
            services.RemoveAll<INotaRepository>();
            services.RemoveAll<IEstoqueClient>();
            services.RemoveAll<IDatabaseReadinessProbe>();
            services.RemoveAll<IRedisReadinessProbe>();
            services.AddSingleton<IImprimirNotaUseCase>(UseCase);
            services.AddSingleton<INotaRepository>(NotaRepository);
            services.AddSingleton<IEstoqueClient>(EstoqueClient);
            services.AddSingleton<IDatabaseReadinessProbe>(DatabaseProbe);
            services.AddSingleton<IRedisReadinessProbe>(RedisProbe);
        });
    }
}

public sealed class FakeEstoqueClient : IEstoqueClient
{
    public int ResolveCalls { get; private set; }
    public IReadOnlyCollection<Guid>? LastResolvedIds { get; private set; }
    public string? LastCorrelationId { get; private set; }
    public string? LastAuthorization { get; private set; }
    public Result<IReadOnlyList<ProdutoSnapshot>>? ResultToReturn { get; set; }

    public void Reset()
    {
        ResolveCalls = 0;
        LastResolvedIds = null;
        LastCorrelationId = null;
        LastAuthorization = null;
        ResultToReturn = null;
    }

    public Task<Result<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        ResolveCalls++;
        LastResolvedIds = produtoIds.ToArray();
        LastCorrelationId = correlationId;
        LastAuthorization = authorization;
        var result = ResultToReturn ?? Result<IReadOnlyList<ProdutoSnapshot>>.Success(
            produtoIds.Select((id, index) => new ProdutoSnapshot(
                id,
                $"SKU-AUTH-{index + 1}",
                $"Produto autoritativo {index + 1}")).ToArray());
        return Task.FromResult(result);
    }

    public Task<Result> BaixarAsync(
        BaixaEstoqueRequest request,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success());
}

public sealed class FakeNotaRepository : INotaRepository
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    public Result<NotaFiscal> GetResult { get; set; } =
        Result<NotaFiscal>.Failure(Faturamento.Domain.Common.Errors.InvoiceNotFound);
    public Result<IReadOnlyList<NotaFiscal>> ListResult { get; set; } =
        Result<IReadOnlyList<NotaFiscal>>.Success([]);
    public Result<NotaFiscal>? MutationResult { get; set; }
    public Result DeleteResult { get; set; } = Result.Success();
    public IReadOnlyList<ItemNota>? LastItems { get; private set; }
    public long? LastBeforeNumero { get; private set; }
    public int? LastTake { get; private set; }

    public void Reset()
    {
        GetResult = Result<NotaFiscal>.Failure(Faturamento.Domain.Common.Errors.InvoiceNotFound);
        ListResult = Result<IReadOnlyList<NotaFiscal>>.Success([]);
        MutationResult = null;
        DeleteResult = Result.Success();
        LastItems = null;
        LastBeforeNumero = null;
        LastTake = null;
    }

    public Task<Result<NotaFiscal>> CreateAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        LastItems = itens;
        return Task.FromResult(MutationResult ?? CreateInvoice(id, 101, itens, now));
    }

    public Task<Result<NotaFiscal>> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(GetResult);

    public Task<Result<IReadOnlyList<NotaFiscal>>> ListAsync(
        long? beforeNumero,
        int take,
        CancellationToken cancellationToken)
    {
        LastBeforeNumero = beforeNumero;
        LastTake = take;
        return Task.FromResult(ListResult);
    }

    public Task<Result<NotaFiscal>> ReplaceItemsAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        LastItems = itens;
        return Task.FromResult(MutationResult ?? CreateInvoice(id, 101, itens, now));
    }

    public Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(DeleteResult);

    public static Result<NotaFiscal> CreateInvoice(
        Guid? id = null,
        long numero = 101,
        IReadOnlyList<ItemNota>? items = null,
        DateTimeOffset? now = null)
    {
        var invoiceId = id ?? Guid.NewGuid();
        var createdAt = now ?? Now;
        var invoiceItems = items ??
        [
            ItemNota.Restore(
                Guid.NewGuid(),
                invoiceId,
                Guid.NewGuid(),
                "SKU-1",
                "Produto 1",
                2,
                createdAt).Value!,
        ];
        return NotaFiscal.Restore(
            invoiceId,
            numero,
            StatusNF.Aberta,
            invoiceItems,
            createdAt,
            createdAt,
            null);
    }
}

public sealed class FakeImprimirNotaUseCase : IImprimirNotaUseCase
{
    private static readonly DateTimeOffset ClosedAt =
        new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    public int CallCount { get; private set; }
    public Guid? NotaId { get; private set; }
    public string? IdempotencyKey { get; private set; }
    public string? CorrelationId { get; private set; }
    public string? Authorization { get; private set; }
    public Result<ImprimirNotaResult> Result { get; set; } = Success();

    public void Reset()
    {
        CallCount = 0;
        NotaId = null;
        IdempotencyKey = null;
        CorrelationId = null;
        Authorization = null;
        Result = Success();
    }

    public Task<Result<ImprimirNotaResult>> ExecuteAsync(
        Guid notaId,
        string? idempotencyKey,
        string correlationId,
        string? authorization,
        CancellationToken cancellationToken)
    {
        CallCount++;
        NotaId = notaId;
        IdempotencyKey = idempotencyKey;
        CorrelationId = correlationId;
        Authorization = authorization;
        return Task.FromResult(Result);
    }

    public static Result<ImprimirNotaResult> Success(bool replayed = false) =>
        Result<ImprimirNotaResult>.Success(new ImprimirNotaResult(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            42,
            StatusNF.Fechada,
            ClosedAt,
            replayed));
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
