using Microsoft.Extensions.Configuration;

namespace Faturamento.Infrastructure.Messaging;

public sealed record RabbitMqSettings(
    bool Habilitado,
    string StringConexao,
    ushort PrefetchCount,
    TimeSpan TempoLimiteOperacao,
    TimeSpan TempoLimiteConsumo,
    int MaximoRetentativas,
    TimeSpan IntervaloPollingOutbox,
    int TamanhoLoteOutbox)
{
    public const string StringConexaoPadraoLocal = "amqp://korpo:change-me-local@localhost:5672/";
    public const ushort PrefetchCountPadrao = 10;
    public const int TempoLimiteOperacaoSegundosPadrao = 5;
    public const int TempoLimiteConsumoSegundosPadrao = 10;
    public const int MaximoRetentativasPadrao = 3;
    public const int IntervaloPollingOutboxMsPadrao = 500;
    public const int TamanhoLoteOutboxPadrao = 20;

    private static readonly string[] PlaceholdersInseguros =
    [
        "change-me",
        "guest:guest",
        "development",
        "dev-only",
    ];

    public static RabbitMqSettings DaConfiguracao(
        IConfiguration configuracao,
        bool ehProducao)
    {
        ArgumentNullException.ThrowIfNull(configuracao);

        var habilitado = !string.Equals(
            configuracao["RabbitMq:Enabled"],
            "false",
            StringComparison.OrdinalIgnoreCase);

        var stringConexao = configuracao["RabbitMq:ConnectionString"];
        if (!habilitado)
        {
            return new RabbitMqSettings(
                Habilitado: false,
                StringConexao: string.IsNullOrWhiteSpace(stringConexao)
                    ? StringConexaoPadraoLocal
                    : stringConexao.Trim(),
                PrefetchCount: LerUShort(configuracao["RabbitMq:PrefetchCount"], PrefetchCountPadrao, 1, 1000, "RabbitMq:PrefetchCount"),
                TempoLimiteOperacao: TimeSpan.FromSeconds(TempoLimiteOperacaoSegundosPadrao),
                TempoLimiteConsumo: TimeSpan.FromSeconds(
                    LerInt(configuracao["RabbitMq:ConsumerTimeoutSeconds"], TempoLimiteConsumoSegundosPadrao, 1, 300, "RabbitMq:ConsumerTimeoutSeconds")),
                MaximoRetentativas: LerInt(configuracao["RabbitMq:MaxRetries"], MaximoRetentativasPadrao, 1, 10, "RabbitMq:MaxRetries"),
                IntervaloPollingOutbox: TimeSpan.FromMilliseconds(
                    LerInt(configuracao["RabbitMq:OutboxPollingIntervalMs"], IntervaloPollingOutboxMsPadrao, 50, 60_000, "RabbitMq:OutboxPollingIntervalMs")),
                TamanhoLoteOutbox: LerInt(configuracao["RabbitMq:OutboxBatchSize"], TamanhoLoteOutboxPadrao, 1, 200, "RabbitMq:OutboxBatchSize"));
        }

        if (string.IsNullOrWhiteSpace(stringConexao))
        {
            if (ehProducao)
            {
                throw new InvalidOperationException(
                    "RabbitMq:ConnectionString é obrigatório em produção quando RabbitMq:Enabled=true.");
            }

            stringConexao = StringConexaoPadraoLocal;
        }

        var normalizada = stringConexao.Trim();
        ValidarUri(normalizada, ehProducao);

        return new RabbitMqSettings(
            Habilitado: true,
            StringConexao: normalizada,
            PrefetchCount: LerUShort(configuracao["RabbitMq:PrefetchCount"], PrefetchCountPadrao, 1, 1000, "RabbitMq:PrefetchCount"),
            TempoLimiteOperacao: TimeSpan.FromSeconds(TempoLimiteOperacaoSegundosPadrao),
            TempoLimiteConsumo: TimeSpan.FromSeconds(
                LerInt(configuracao["RabbitMq:ConsumerTimeoutSeconds"], TempoLimiteConsumoSegundosPadrao, 1, 300, "RabbitMq:ConsumerTimeoutSeconds")),
            MaximoRetentativas: LerInt(configuracao["RabbitMq:MaxRetries"], MaximoRetentativasPadrao, 1, 10, "RabbitMq:MaxRetries"),
            IntervaloPollingOutbox: TimeSpan.FromMilliseconds(
                LerInt(configuracao["RabbitMq:OutboxPollingIntervalMs"], IntervaloPollingOutboxMsPadrao, 50, 60_000, "RabbitMq:OutboxPollingIntervalMs")),
            TamanhoLoteOutbox: LerInt(configuracao["RabbitMq:OutboxBatchSize"], TamanhoLoteOutboxPadrao, 1, 200, "RabbitMq:OutboxBatchSize"));
    }

    private static void ValidarUri(string valor, bool ehProducao)
    {
        if (!Uri.TryCreate(valor, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, "amqp", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, "amqps", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "RabbitMq:ConnectionString deve ser uma URI AMQP ou AMQPS válida.");
        }

        if (ehProducao && PlaceholdersInseguros.Any(p =>
            valor.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "RabbitMq:ConnectionString não pode conter credenciais padrão ou placeholders em produção.");
        }
    }

    private static ushort LerUShort(string? valor, ushort padrao, ushort minimo, ushort maximo, string nome)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            return padrao;
        }

        if (!ushort.TryParse(valor, out var convertido) || convertido < minimo || convertido > maximo)
        {
            throw new InvalidOperationException($"{nome} deve estar entre {minimo} e {maximo}.");
        }

        return convertido;
    }

    private static int LerInt(string? valor, int padrao, int minimo, int maximo, string nome)
    {
        if (string.IsNullOrWhiteSpace(valor))
        {
            return padrao;
        }

        if (!int.TryParse(valor, out var convertido) || convertido < minimo || convertido > maximo)
        {
            throw new InvalidOperationException($"{nome} deve estar entre {minimo} e {maximo}.");
        }

        return convertido;
    }
}
