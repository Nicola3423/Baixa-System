using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Faturamento.Infrastructure.HttpClients;

/// <summary>
/// Política de resiliência em nível de processo para o serviço de estoque. O disjuntor envolve
/// a política de retentativas, de modo que uma operação esgotada conta como uma falha consecutiva.
/// </summary>
public sealed class EstoqueResiliencePolicy
{
    public const string NomeMedidor = "Korp.Faturamento.Resilience";

    private static readonly Meter Medidor = new(NomeMedidor);
    private static readonly Counter<long> ContadorRetentativas = Medidor.CreateCounter<long>(
        "korp.faturamento.stock.retry",
        unit: "{attempt}",
        description: "Retentativas enviadas ao serviço de estoque.");
    private static readonly Counter<long> ContadorTransicoesCircuito = Medidor.CreateCounter<long>(
        "korp.faturamento.circuit_breaker.transition",
        unit: "{transition}",
        description: "Transições de estado do circuit breaker de estoque.");

    public static readonly IReadOnlyList<TimeSpan> AtrasosRetentativa = Array.AsReadOnly(
        new[]
        {
            TimeSpan.FromMilliseconds(200),
            TimeSpan.FromMilliseconds(400),
            TimeSpan.FromMilliseconds(800),
        });

    public static readonly TimeSpan TempoLimiteTentativa = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan DuracaoAberturaCircuito = TimeSpan.FromSeconds(30);
    public const int FalhasParaAbrirCircuito = 3;

    private readonly ILogger<EstoqueResiliencePolicy> _logger;
    private readonly AsyncCircuitBreakerPolicy<HttpResponseMessage> _disjuntor;
    private readonly ObservableGauge<int> _medidorEstadoCircuito;
    private int _ultimoEstadoCircuitoRegistrado = (int)CircuitState.Closed;

    public EstoqueResiliencePolicy(ILogger<EstoqueResiliencePolicy> logger)
        : this(logger, EstoqueResilienceSettings.Padrao)
    {
    }

    public EstoqueResiliencePolicy(
        ILogger<EstoqueResiliencePolicy> logger,
        EstoqueResilienceSettings configuracoes)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(configuracoes);

        _logger = logger;

        var tempoLimite = Policy.TimeoutAsync<HttpResponseMessage>(
            configuracoes.TempoLimiteTentativa,
            TimeoutStrategy.Optimistic);

        var retentativa = CriarConstrutorPoliticaTransitoria()
            .WaitAndRetryAsync(
                configuracoes.AtrasosRetentativa,
                onRetry: (resultado, atraso, tentativa, contexto) =>
                {
                    // Uma resposta que será repetida nunca chegará ao chamador;
                    // descarte-a agora para que a conexão possa ser reutilizada.
                    resultado.Result?.Dispose();
                    ContadorRetentativas.Add(
                        1,
                        new KeyValuePair<string, object?>("dependency", "estoque"),
                        new KeyValuePair<string, object?>("reason", Descrever(resultado)));
                    _logger.LogWarning(
                        "Repetindo requisição ao serviço de estoque. Attempt={Attempt} DelayMs={DelayMs} InvoiceId={InvoiceId} CorrelationId={CorrelationId} Reason={Reason}",
                        tentativa,
                        atraso.TotalMilliseconds,
                        LerContexto(contexto, "InvoiceId"),
                        LerContexto(contexto, "CorrelationId"),
                        Descrever(resultado));
                });

        _disjuntor = CriarConstrutorPoliticaTransitoria()
            .CircuitBreakerAsync(
                configuracoes.FalhasParaAbrirCircuito,
                configuracoes.DuracaoAberturaCircuito,
                onBreak: (resultado, duracao, contexto) =>
                {
                    var estadoAnterior = TrocarEstadoRegistrado(CircuitState.Open);
                    RegistrarTransicaoCircuito(CircuitState.Open);
                    _logger.LogWarning(
                        "Circuit breaker do estoque alterou estado. PreviousState={PreviousState} NewState={NewState} BreakDurationMs={BreakDurationMs} InvoiceId={InvoiceId} CorrelationId={CorrelationId} Reason={Reason}",
                        estadoAnterior,
                        CircuitState.Open,
                        duracao.TotalMilliseconds,
                        LerContexto(contexto, "InvoiceId"),
                        LerContexto(contexto, "CorrelationId"),
                        Descrever(resultado));
                },
                onReset: contexto =>
                {
                    var estadoAnterior = TrocarEstadoRegistrado(CircuitState.Closed);
                    RegistrarTransicaoCircuito(CircuitState.Closed);
                    _logger.LogInformation(
                        "Circuit breaker do estoque alterou estado. PreviousState={PreviousState} NewState={NewState} InvoiceId={InvoiceId} CorrelationId={CorrelationId}",
                        estadoAnterior,
                        CircuitState.Closed,
                        LerContexto(contexto, "InvoiceId"),
                        LerContexto(contexto, "CorrelationId"));
                },
                onHalfOpen: () =>
                {
                    var estadoAnterior = TrocarEstadoRegistrado(CircuitState.HalfOpen);
                    RegistrarTransicaoCircuito(CircuitState.HalfOpen);
                    _logger.LogInformation(
                        "Circuit breaker do estoque alterou estado. PreviousState={PreviousState} NewState={NewState}",
                        estadoAnterior,
                        CircuitState.HalfOpen);
                });

        _medidorEstadoCircuito = Medidor.CreateObservableGauge(
            "korp.faturamento.circuit_breaker.state",
            () => new Measurement<int>(
                (int)_disjuntor.CircuitState,
                new KeyValuePair<string, object?>("dependency", "estoque")),
            description: "Estado do circuito: 0=fechado, 1=aberto, 2=meio-aberto, 3=isolado.");

        Pipeline = Policy.WrapAsync(_disjuntor, retentativa, tempoLimite);
    }

    public IAsyncPolicy<HttpResponseMessage> Pipeline { get; }

    public CircuitState EstadoCircuito => _disjuntor.CircuitState;

    private static PolicyBuilder<HttpResponseMessage> CriarConstrutorPoliticaTransitoria() =>
        Policy<HttpResponseMessage>
            .Handle<HttpRequestException>()
            .Or<TimeoutRejectedException>()
            .OrResult(EhStatusTransitorio);

    private static bool EhStatusTransitorio(HttpResponseMessage resposta) =>
        resposta.StatusCode is HttpStatusCode.RequestTimeout or
            HttpStatusCode.TooManyRequests ||
        (int)resposta.StatusCode >= 500;

    private static string Descrever(DelegateResult<HttpResponseMessage> resultado) =>
        resultado.Exception?.GetType().Name ??
        $"HTTP_{(int)resultado.Result!.StatusCode}";

    private static string LerContexto(Context contexto, string chave) =>
        contexto.TryGetValue(chave, out var valor) && valor is not null
            ? valor.ToString() ?? string.Empty
            : string.Empty;

    private CircuitState TrocarEstadoRegistrado(CircuitState proximoEstado) =>
        (CircuitState)Interlocked.Exchange(
            ref _ultimoEstadoCircuitoRegistrado,
            (int)proximoEstado);

    private static void RegistrarTransicaoCircuito(CircuitState proximoEstado) =>
        ContadorTransicoesCircuito.Add(
            1,
            new KeyValuePair<string, object?>("dependency", "estoque"),
            new KeyValuePair<string, object?>(
                "new_state",
                proximoEstado.ToString().ToLowerInvariant()));
}

public sealed class EstoqueResilienceSettings
{
    public static EstoqueResilienceSettings Padrao { get; } = new(
        EstoqueResiliencePolicy.AtrasosRetentativa,
        EstoqueResiliencePolicy.TempoLimiteTentativa,
        EstoqueResiliencePolicy.DuracaoAberturaCircuito,
        EstoqueResiliencePolicy.FalhasParaAbrirCircuito);

    public EstoqueResilienceSettings(
        IEnumerable<TimeSpan> atrasosRetentativa,
        TimeSpan tempoLimiteTentativa,
        TimeSpan duracaoAberturaCircuito,
        int falhasParaAbrirCircuito)
    {
        ArgumentNullException.ThrowIfNull(atrasosRetentativa);

        var atrasos = atrasosRetentativa.ToArray();
        if (atrasos.Length != 3 || atrasos.Any(atraso => atraso < TimeSpan.Zero))
        {
            throw new ArgumentException(
                "São obrigatórios exatamente três atrasos de retentativa não negativos.",
                nameof(atrasosRetentativa));
        }

        if (tempoLimiteTentativa <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tempoLimiteTentativa),
                "O tempo limite da tentativa deve ser positivo.");
        }

        if (duracaoAberturaCircuito <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(duracaoAberturaCircuito),
                "A duração de abertura do circuito deve ser positiva.");
        }

        if (falhasParaAbrirCircuito <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(falhasParaAbrirCircuito),
                "O limite de falhas do circuito deve ser positivo.");
        }

        AtrasosRetentativa = Array.AsReadOnly(atrasos);
        TempoLimiteTentativa = tempoLimiteTentativa;
        DuracaoAberturaCircuito = duracaoAberturaCircuito;
        FalhasParaAbrirCircuito = falhasParaAbrirCircuito;
    }

    public IReadOnlyList<TimeSpan> AtrasosRetentativa { get; }

    public TimeSpan TempoLimiteTentativa { get; }

    public TimeSpan DuracaoAberturaCircuito { get; }

    public int FalhasParaAbrirCircuito { get; }
}
