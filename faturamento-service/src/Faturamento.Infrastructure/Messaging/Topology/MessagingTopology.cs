using RabbitMQ.Client;

namespace Faturamento.Infrastructure.Messaging;

public static class MessagingTopology
{
    public const string ExchangeEventos = "korpo.events";
    public const string ExchangeRetry = "korpo.retry";
    public const string ExchangeDlx = "korpo.dlx";

    public const string FilaBaixaSolicitada = "estoque.baixa.solicitada";
    public const string FilaBaixaResultado = "faturamento.baixa.resultado";
    public const string FilaProdutosCatalogo = "faturamento.produtos.catalogo";

    public const string RkBaixaSolicitada = "faturamento.baixa.solicitada";
    public const string RkNotaFechada = "faturamento.nota.fechada";
    public const string RkBaixaConfirmada = "estoque.baixa.confirmada";
    public const string RkBaixaRejeitada = "estoque.baixa.rejeitada";
    public const string RkProdutoCriado = "estoque.produto.criado";
    public const string RkProdutoAtualizado = "estoque.produto.atualizado";
    public const string RkProdutoRemovido = "estoque.produto.removido";

    public static readonly IReadOnlyList<RetryNivel> NiveisRetry = Array.AsReadOnly(
    [
        new RetryNivel("1s", TimeSpan.FromSeconds(1)),
        new RetryNivel("5s", TimeSpan.FromSeconds(5)),
        new RetryNivel("30s", TimeSpan.FromSeconds(30)),
    ]);

    public static string ObterNomeDlq(string filaPrincipal) => $"{filaPrincipal}.dlq";

    public static string ObterNomeFilaRetry(string filaPrincipal, int numeroTentativa)
    {
        if (numeroTentativa <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(numeroTentativa),
                "O número da tentativa de retry deve ser positivo.");
        }

        var indice = Math.Min(numeroTentativa - 1, NiveisRetry.Count - 1);
        return $"{filaPrincipal}.retry.{NiveisRetry[indice].Sufixo}";
    }

    public static TimeSpan ObterAtrasoOutbox(int numeroTentativa)
    {
        var segundos = numeroTentativa switch
        {
            <= 1 => 1,
            2 => 5,
            3 => 30,
            _ => 60,
        };
        return TimeSpan.FromSeconds(segundos);
    }

    public static bool DeveEnviarParaDlq(int tentativasAnteriores, int maximoRetentativas) =>
        tentativasAnteriores >= maximoRetentativas;

    public static async Task DeclararTopologiaAsync(
        IChannel canal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canal);

        await canal.ExchangeDeclareAsync(
            exchange: ExchangeEventos,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await canal.ExchangeDeclareAsync(
            exchange: ExchangeRetry,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await canal.ExchangeDeclareAsync(
            exchange: ExchangeDlx,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await DeclararConjuntoFilaAsync(
            canal,
            FilaBaixaSolicitada,
            [RkBaixaSolicitada],
            cancellationToken).ConfigureAwait(false);

        await DeclararConjuntoFilaAsync(
            canal,
            FilaBaixaResultado,
            [RkBaixaConfirmada, RkBaixaRejeitada],
            cancellationToken).ConfigureAwait(false);

        await DeclararConjuntoFilaAsync(
            canal,
            FilaProdutosCatalogo,
            [RkProdutoCriado, RkProdutoAtualizado, RkProdutoRemovido],
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeclararConjuntoFilaAsync(
        IChannel canal,
        string filaPrincipal,
        IReadOnlyList<string> chavesRoteamento,
        CancellationToken cancellationToken)
    {
        var nomeDlq = ObterNomeDlq(filaPrincipal);

        await canal.QueueDeclareAsync(
            queue: nomeDlq,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await canal.QueueBindAsync(
            queue: nomeDlq,
            exchange: ExchangeDlx,
            routingKey: nomeDlq,
            arguments: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await canal.QueueDeclareAsync(
            queue: filaPrincipal,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = ExchangeDlx,
                ["x-dead-letter-routing-key"] = nomeDlq,
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        foreach (var routingKey in chavesRoteamento)
        {
            await canal.QueueBindAsync(
                queue: filaPrincipal,
                exchange: ExchangeEventos,
                routingKey: routingKey,
                arguments: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        foreach (var nivel in NiveisRetry)
        {
            var nomeRetry = $"{filaPrincipal}.retry.{nivel.Sufixo}";
            await canal.QueueDeclareAsync(
                queue: nomeRetry,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    ["x-message-ttl"] = (int)nivel.Atraso.TotalMilliseconds,
                    ["x-dead-letter-exchange"] = string.Empty,
                    ["x-dead-letter-routing-key"] = filaPrincipal,
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);

            await canal.QueueBindAsync(
                queue: nomeRetry,
                exchange: ExchangeRetry,
                routingKey: nomeRetry,
                arguments: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }
}

public sealed record RetryNivel(string Sufixo, TimeSpan Atraso);
