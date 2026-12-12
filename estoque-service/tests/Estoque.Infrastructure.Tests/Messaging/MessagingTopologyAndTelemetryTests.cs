using System.Diagnostics;
using System.Text;
using Estoque.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;

namespace Estoque.Infrastructure.Tests.Messaging;

public sealed class MessagingTopologyAndTelemetryTests
{
    [Fact]
    public void MessagingTopology_ResolveFilasRetryDlqEAtrasosOutbox()
    {
        Assert.Equal("estoque.baixa.solicitada.dlq", MessagingTopology.ObterNomeDlq(MessagingTopology.FilaBaixaSolicitada));
        Assert.Equal("faturamento.produtos.catalogo.dlq", MessagingTopology.ObterNomeDlq(MessagingTopology.FilaProdutosCatalogo));
        Assert.Equal("faturamento.produtos.catalogo.retry.1s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaProdutosCatalogo, 1));
        Assert.Equal("estoque.baixa.solicitada.retry.1s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaSolicitada, 1));
        Assert.Equal("estoque.baixa.solicitada.retry.5s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaSolicitada, 2));
        Assert.Equal("estoque.baixa.solicitada.retry.30s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaSolicitada, 3));
        Assert.Equal("estoque.baixa.solicitada.retry.30s", MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaSolicitada, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => MessagingTopology.ObterNomeFilaRetry(MessagingTopology.FilaBaixaSolicitada, 0));

        Assert.Equal(TimeSpan.FromSeconds(1), MessagingTopology.ObterAtrasoOutbox(1));
        Assert.Equal(TimeSpan.FromSeconds(5), MessagingTopology.ObterAtrasoOutbox(2));
        Assert.Equal(TimeSpan.FromSeconds(30), MessagingTopology.ObterAtrasoOutbox(3));
        Assert.Equal(TimeSpan.FromSeconds(60), MessagingTopology.ObterAtrasoOutbox(4));

        Assert.False(MessagingTopology.DeveEnviarParaDlq(2, 3));
        Assert.True(MessagingTopology.DeveEnviarParaDlq(3, 3));
    }

    [Fact]
    public void MessagingTelemetry_PropagaTraceW3CExtraiCabecalhosERegistraMetricas()
    {
        var atividadesIniciadas = new List<Activity>();
        using var ouvinte = new ActivityListener
        {
            ShouldListenTo = fonte => fonte.Name == MessagingTelemetry.NomeFonteAtividade,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = atividade => atividadesIniciadas.Add(atividade),
        };
        ActivitySource.AddActivityListener(ouvinte);

        using var raiz = new Activity("http-request");
        raiz.SetIdFormat(ActivityIdFormat.W3C);
        raiz.TraceStateString = "korpo=v1";
        raiz.SetTag("correlation.id", "corr-123");
        raiz.Start();

        var capturado = MessagingTelemetry.CapturarContextoAtual();
        Assert.Equal(raiz.Id, capturado.TraceParent);
        Assert.Equal("korpo=v1", capturado.TraceState);
        Assert.Equal("corr-123", capturado.CorrelationId);

        using var produtor = MessagingTelemetry.IniciarAtividadeProdutor(
            MessagingTopology.ExchangeEventos,
            MessagingTopology.RkBaixaConfirmada,
            Guid.NewGuid(),
            "corr-123",
            capturado.TraceParent,
            capturado.TraceState);
        Assert.NotNull(produtor);
        Assert.Equal(raiz.TraceId, produtor!.TraceId);

        var cabecalhos = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [MessagingTelemetry.CabecalhoTraceParent] = Encoding.UTF8.GetBytes(produtor.Id!),
            [MessagingTelemetry.CabecalhoTraceState] = "korpo=v1",
            [MessagingTelemetry.CabecalhoCorrelationId] = new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes("corr-123")),
            [MessagingTelemetry.CabecalhoRetryCount] = Encoding.UTF8.GetBytes("2"),
        };

        Assert.Equal("corr-123", MessagingTelemetry.LerCabecalhoTexto(cabecalhos, MessagingTelemetry.CabecalhoCorrelationId));
        Assert.Equal(2, MessagingTelemetry.LerContadorRetry(cabecalhos));
        Assert.Equal(1, MessagingTelemetry.LerContadorRetry(new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = 1L }));
        Assert.Equal(3, MessagingTelemetry.LerContadorRetry(new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = (short)3 }));
        Assert.Equal(2, MessagingTelemetry.LerContadorRetry(new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = (byte)2 }));
        Assert.Equal(4, MessagingTelemetry.LerContadorRetry(new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = "4" }));
        Assert.Equal(0, MessagingTelemetry.LerContadorRetry(new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = "invalid" }));
        Assert.Equal(0, MessagingTelemetry.LerContadorRetry(null));

        using var consumidor = MessagingTelemetry.IniciarAtividadeConsumidor(
            MessagingTopology.FilaBaixaSolicitada,
            MessagingTopology.RkBaixaSolicitada,
            Guid.NewGuid().ToString("D"),
            "corr-123",
            cabecalhos);
        Assert.NotNull(consumidor);
        Assert.Equal(raiz.TraceId, consumidor!.TraceId);

        MessagingTelemetry.AtualizarOutboxPendentes(5);
        MessagingTelemetry.RegistrarPublicacao(MessagingTopology.RkBaixaConfirmada, "published");
        MessagingTelemetry.RegistrarConsumo(MessagingTopology.FilaBaixaSolicitada, MessagingTopology.RkBaixaSolicitada, "ack", 0.05);
        MessagingTelemetry.RegistrarDlq(MessagingTopology.FilaBaixaSolicitada, "invalid_json");
        Assert.True(atividadesIniciadas.Count >= 2);
    }

    [Fact]
    public async Task RabbitMqConnectionManager_CriaPropriedadesERespondeReadinessQuandoDesabilitadoOuIndisponivel()
    {
        var publicacao = new PublicacaoAmqp(
            Guid.NewGuid(),
            MessagingTopology.RkBaixaConfirmada,
            MessagingTopology.RkBaixaConfirmada,
            "{}",
            "corr-props",
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
            "korpo=1",
            new Dictionary<string, object?> { [MessagingTelemetry.CabecalhoRetryCount] = 1 });

        var props = RabbitMqConnectionManager.CriarPropriedades(publicacao);
        Assert.Equal(DeliveryModes.Persistent, props.DeliveryMode);
        Assert.Equal("application/json", props.ContentType);
        Assert.Equal(publicacao.MensagemId.ToString("D"), props.MessageId);
        Assert.Equal("corr-props", props.CorrelationId);
        Assert.Equal(1, props.Headers![MessagingTelemetry.CabecalhoRetryCount]);

        var desabilitado = new RabbitMqConnectionManager(
            MessagingTestHelpers.CriarSettings(habilitado: false),
            NullLogger<RabbitMqConnectionManager>.Instance);
        Assert.False(desabilitado.Habilitado);
        Assert.True(await desabilitado.EstaSaudavelAsync(CancellationToken.None));
        await desabilitado.DisposeAsync();

        var indisponivel = new RabbitMqConnectionManager(
            new RabbitMqSettings(
                Habilitado: true,
                StringConexao: "amqp://korpo:change-me-local@127.0.0.1:1/",
                PrefetchCount: 10,
                TempoLimiteOperacao: TimeSpan.FromMilliseconds(300),
                TempoLimiteConsumo: TimeSpan.FromSeconds(5),
                MaximoRetentativas: 3,
                IntervaloPollingOutbox: TimeSpan.FromMilliseconds(100),
                TamanhoLoteOutbox: 10),
            NullLogger<RabbitMqConnectionManager>.Instance);
        Assert.False(await indisponivel.EstaSaudavelAsync(CancellationToken.None));
        await indisponivel.DisposeAsync();
    }
}
