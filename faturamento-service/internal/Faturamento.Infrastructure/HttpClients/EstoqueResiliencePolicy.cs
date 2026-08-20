using System.Diagnostics.Metrics;
using System.Net;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Faturamento.Infrastructure.HttpClients;

/// <summary>
/// Process-wide resilience policy for the stock service. The breaker wraps the
/// retry policy, so one exhausted operation counts as one consecutive failure.
/// </summary>
public sealed class EstoqueResiliencePolicy
{
    public const string MeterName = "Korp.Faturamento.Resilience";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> RetryCounter = Meter.CreateCounter<long>(
        "korp.faturamento.stock.retry",
        unit: "{attempt}",
        description: "Retries issued to the stock service.");
    private static readonly Counter<long> CircuitTransitionCounter = Meter.CreateCounter<long>(
        "korp.faturamento.circuit_breaker.transition",
        unit: "{transition}",
        description: "Stock circuit-breaker state transitions.");

    public static readonly IReadOnlyList<TimeSpan> RetryDelays = Array.AsReadOnly(
        new[]
        {
            TimeSpan.FromMilliseconds(200),
            TimeSpan.FromMilliseconds(400),
            TimeSpan.FromMilliseconds(800),
        });

    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(30);
    public const int FailuresBeforeBreaking = 3;

    private readonly ILogger<EstoqueResiliencePolicy> _logger;
    private readonly AsyncCircuitBreakerPolicy<HttpResponseMessage> _circuitBreaker;
    private readonly ObservableGauge<int> _circuitStateGauge;
    private int _lastLoggedCircuitState = (int)CircuitState.Closed;

    public EstoqueResiliencePolicy(ILogger<EstoqueResiliencePolicy> logger)
        : this(logger, EstoqueResilienceSettings.Default)
    {
    }

    public EstoqueResiliencePolicy(
        ILogger<EstoqueResiliencePolicy> logger,
        EstoqueResilienceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(settings);

        _logger = logger;

        var timeout = Policy.TimeoutAsync<HttpResponseMessage>(
            settings.AttemptTimeout,
            TimeoutStrategy.Optimistic);

        var retry = CreateTransientPolicyBuilder()
            .WaitAndRetryAsync(
                settings.RetryDelays,
                onRetry: (outcome, delay, attempt, context) =>
                {
                    // A response which is about to be retried will never reach the
                    // caller; dispose it now so its connection can be reused.
                    outcome.Result?.Dispose();
                    RetryCounter.Add(
                        1,
                        new KeyValuePair<string, object?>("dependency", "estoque"),
                        new KeyValuePair<string, object?>("reason", Describe(outcome)));
                    _logger.LogWarning(
                        "Retrying stock request. Attempt={Attempt} DelayMs={DelayMs} InvoiceId={InvoiceId} CorrelationId={CorrelationId} Reason={Reason}",
                        attempt,
                        delay.TotalMilliseconds,
                        ReadContext(context, "InvoiceId"),
                        ReadContext(context, "CorrelationId"),
                        Describe(outcome));
                });

        _circuitBreaker = CreateTransientPolicyBuilder()
            .CircuitBreakerAsync(
                settings.FailuresBeforeBreaking,
                settings.BreakDuration,
                onBreak: (outcome, duration, context) =>
                {
                    var previousState = ExchangeLoggedState(CircuitState.Open);
                    RecordCircuitTransition(CircuitState.Open);
                    _logger.LogWarning(
                        "Stock circuit breaker transitioned. PreviousState={PreviousState} NewState={NewState} BreakDurationMs={BreakDurationMs} InvoiceId={InvoiceId} CorrelationId={CorrelationId} Reason={Reason}",
                        previousState,
                        CircuitState.Open,
                        duration.TotalMilliseconds,
                        ReadContext(context, "InvoiceId"),
                        ReadContext(context, "CorrelationId"),
                        Describe(outcome));
                },
                onReset: context =>
                {
                    var previousState = ExchangeLoggedState(CircuitState.Closed);
                    RecordCircuitTransition(CircuitState.Closed);
                    _logger.LogInformation(
                        "Stock circuit breaker transitioned. PreviousState={PreviousState} NewState={NewState} InvoiceId={InvoiceId} CorrelationId={CorrelationId}",
                        previousState,
                        CircuitState.Closed,
                        ReadContext(context, "InvoiceId"),
                        ReadContext(context, "CorrelationId"));
                },
                onHalfOpen: () =>
                {
                    var previousState = ExchangeLoggedState(CircuitState.HalfOpen);
                    RecordCircuitTransition(CircuitState.HalfOpen);
                    _logger.LogInformation(
                        "Stock circuit breaker transitioned. PreviousState={PreviousState} NewState={NewState}",
                        previousState,
                        CircuitState.HalfOpen);
                });

        _circuitStateGauge = Meter.CreateObservableGauge(
            "korp.faturamento.circuit_breaker.state",
            () => new Measurement<int>(
                (int)_circuitBreaker.CircuitState,
                new KeyValuePair<string, object?>("dependency", "estoque")),
            description: "Circuit state: 0=closed, 1=open, 2=half-open, 3=isolated.");

        Pipeline = Policy.WrapAsync(_circuitBreaker, retry, timeout);
    }

    public IAsyncPolicy<HttpResponseMessage> Pipeline { get; }

    public CircuitState CircuitState => _circuitBreaker.CircuitState;

    private static PolicyBuilder<HttpResponseMessage> CreateTransientPolicyBuilder() =>
        Policy<HttpResponseMessage>
            .Handle<HttpRequestException>()
            .Or<TimeoutRejectedException>()
            .OrResult(IsTransientStatus);

    private static bool IsTransientStatus(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.RequestTimeout or
            HttpStatusCode.TooManyRequests ||
        (int)response.StatusCode >= 500;

    private static string Describe(DelegateResult<HttpResponseMessage> outcome) =>
        outcome.Exception?.GetType().Name ??
        $"HTTP_{(int)outcome.Result!.StatusCode}";

    private static string ReadContext(Context context, string key) =>
        context.TryGetValue(key, out var value) && value is not null
            ? value.ToString() ?? string.Empty
            : string.Empty;

    private CircuitState ExchangeLoggedState(CircuitState nextState) =>
        (CircuitState)Interlocked.Exchange(
            ref _lastLoggedCircuitState,
            (int)nextState);

    private static void RecordCircuitTransition(CircuitState nextState) =>
        CircuitTransitionCounter.Add(
            1,
            new KeyValuePair<string, object?>("dependency", "estoque"),
            new KeyValuePair<string, object?>(
                "new_state",
                nextState.ToString().ToLowerInvariant()));
}

public sealed class EstoqueResilienceSettings
{
    public static EstoqueResilienceSettings Default { get; } = new(
        EstoqueResiliencePolicy.RetryDelays,
        EstoqueResiliencePolicy.AttemptTimeout,
        EstoqueResiliencePolicy.BreakDuration,
        EstoqueResiliencePolicy.FailuresBeforeBreaking);

    public EstoqueResilienceSettings(
        IEnumerable<TimeSpan> retryDelays,
        TimeSpan attemptTimeout,
        TimeSpan breakDuration,
        int failuresBeforeBreaking)
    {
        ArgumentNullException.ThrowIfNull(retryDelays);

        var delays = retryDelays.ToArray();
        if (delays.Length != 3 || delays.Any(delay => delay < TimeSpan.Zero))
        {
            throw new ArgumentException(
                "Exactly three non-negative retry delays are required.",
                nameof(retryDelays));
        }

        if (attemptTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(attemptTimeout),
                "The attempt timeout must be positive.");
        }

        if (breakDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(breakDuration),
                "The circuit break duration must be positive.");
        }

        if (failuresBeforeBreaking <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(failuresBeforeBreaking),
                "The circuit failure threshold must be positive.");
        }

        RetryDelays = Array.AsReadOnly(delays);
        AttemptTimeout = attemptTimeout;
        BreakDuration = breakDuration;
        FailuresBeforeBreaking = failuresBeforeBreaking;
    }

    public IReadOnlyList<TimeSpan> RetryDelays { get; }

    public TimeSpan AttemptTimeout { get; }

    public TimeSpan BreakDuration { get; }

    public int FailuresBeforeBreaking { get; }
}
