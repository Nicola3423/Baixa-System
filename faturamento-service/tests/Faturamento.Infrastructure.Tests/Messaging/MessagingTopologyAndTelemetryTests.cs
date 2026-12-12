using System.Diagnostics;
using System.Text;
using Faturamento.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;

namespace Faturamento.Infrastructure.Tests.Messaging;

public sealed class MessagingTopologyAndTelemetryTests
{
    [Fact]
    public void MessagingTopologyETelemetry_PropagaTraceW3CECalculaFilas()
    {
        Assert.Equal("faturamento.baixa.resultado.dlq", MessagingTopology.ObterNomeDlq(MessagingTopology.FilaBaixaResultado));
        Assert.Equal("faturamento.produtos.catalogo.dlq", MessagingTopology.ObterNomeDlq(MessagingTopology.FilaProdutosCatalogo));
        Assert.Equal("faturamento.produtos.catalogo.retry.1s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaProdutosCatalogo, 1));
        Assert.Equal("faturamento.baixa.resultado.retry.1s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaResultado, 1));
        Assert.Equal("faturamento.baixa.resultado.retry.5s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaResultado, 2));
        Assert.Equal("faturamento.baixa.resultado.retry.30s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaResultado, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaResultado, 0));

        Assert.Equal(TimeSpan.FromSeconds(1), MessagingTopology.ObterAtrasoOutbox(1));
        Assert.Equal(TimeSpan.FromSeconds(5), MessagingTopology.ObterAtrasoOutbox(2));
        Assert.Equal(TimeSpan.FromSeconds(30), MessagingTopology.ObterAtrasoOutbox(3));
        Assert.Equal(TimeSpan.FromSeconds(60), MessagingTopology.ObterAtrasoOutbox(5));
        Assert.True(MessagingTopology.DeveEnviarParaDlq(3, 3));

        using var ouvinte = new ActivityListener
        {
            ShouldListenTo = fonte => fonte.Name == MessagingTelemetry.NomeFonteAtividade,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(ouvinte);

        using var raiz = new Activity("http-root");
        raiz.SetIdFormat(ActivityIdFormat.W3C);
        raiz.TraceStateString = "korpo=fat";
        raiz.SetTag("correlation.id", "corr-fat-1");
        raiz.Start();

        var capturado = MessagingTelemetry.CapturarContextoAtual();
        Assert.Equal(raiz.Id, capturado.TraceParent);
        Assert.Equal("corr-fat-1", capturado.CorrelationId);

        using var prod = MessagingTelemetry.IniciarAtividadeProdutor(
            MessagingTopology.ExchangeEventos,
            MessagingTopology.RkBaixaSolicitada,
            Guid.NewGuid(),
            "corr-fat-1",
            capturado.TraceParent,
            capturado.TraceState);
        Assert.NotNull(prod);
        Assert.Equal(raiz.TraceId, prod!.TraceId);

        var cabecalhos = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MessagingTelemetry.CabecalhoTraceParent] = Encoding.UTF8.GetBytes(prod.Id!),
            [MessagingTelemetry.CabecalhoTraceState] = "korpo=fat",
            [MessagingTelemetry.CabecalhoCorrelationId] = "corr-fat-1",
            [MessagingTelemetry.CabecalhoRetryCount] = 2,
        };
        using var cons = MessagingTelemetry.IniciarAtividadeConsumidor(
            MessagingTopology.FilaBaixaResultado,
            MessagingTopology.RkBaixaConfirmada,
            Guid.NewGuid().ToString("D"),
            "corr-fat-1",
            cabecalhos);
        Assert.NotNull(cons);
        Assert.Equal(raiz.TraceId, cons!.TraceId);
        Assert.Equal(2, MessagingTelemetry.LerContadorRetry(cabecalhos));
        Assert.Equal(3, MessagingTelemetry.LerContadorRetry(new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = Encoding.UTF8.GetBytes("3") }));
        Assert.Equal(0, MessagingTelemetry.LerContadorRetry(null));

        MessagingTelemetry.AtualizarOutboxPendentes(3);
        MessagingTelemetry.RegistrarPublicacao(MessagingTopology.RkNotaFechada, "published");
        MessagingTelemetry.RegistrarConsumo(MessagingTopology.FilaBaixaResultado, MessagingTopology.RkBaixaConfirmada, "ack", 0.02);
        MessagingTelemetry.RegistrarDlq(MessagingTopology.FilaBaixaResultado, "invalid_payload");
    }

    [Fact]
    public async Task RabbitMqConnectionManager_CriaPropriedadesEValidaReadiness()
    {
        var pub = new PublicacaoAmqp(
            Guid.NewGuid(),
            MessagingTopology.RkBaixaSolicitada,
            MessagingTopology.RkBaixaSolicitada,
            "{}",
            "corr-1",
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
            "state=1",
            new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoDeathReason] = "test" });

        var props = RabbitMqConnectionManager.CriarPropriedades(pub);
        Assert.Equal(DeliveryModes.Persistent, props.DeliveryMode);
        Assert.Equal("application/json", props.ContentType);
        Assert.Equal("test", props.Headers![MessagingTelemetry.CabecalhoDeathReason]);

        await using var desabilitado = new RabbitMqConnectionManager(
            MessagingTestHelpers.CriarSettings(habilitado: false),
            NullLogger<RabbitMqConnectionManager>.Instance);
        Assert.False(desabilitado.Habilitado);
        Assert.True(await desabilitado.EstaSaudavelAsync(CancellationToken.None));

        await using var indisponivel = new RabbitMqConnectionManager(
            new RabbitMqSettings(
                true,
                "amqp://korpo:change-me-local@127.0.0.1:1/",
                10,
                TimeSpan.FromMilliseconds(250),
                TimeSpan.FromSeconds(5),
                3,
                TimeSpan.FromMilliseconds(100),
                10),
            NullLogger<RabbitMqConnectionManager>.Instance);
        Assert.False(await indisponivel.EstaSaudavelAsync(CancellationToken.None));
    }
}
