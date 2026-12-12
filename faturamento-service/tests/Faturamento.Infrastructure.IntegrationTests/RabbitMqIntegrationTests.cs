using System.Text.Json;
using Faturamento.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class RabbitMqIntegrationTests
{
    [RabbitMqFact]
    public async Task RabbitMqConnectionManager_DeclaraTopologiaEPublicaSolicitacaoDeBaixa()
    {
        var url = Environment.GetEnvironmentVariable(RabbitMqFactAttribute.VariavelConexao)!;
        var settings = new RabbitMqSettings(
            Habilitado: true,
            StringConexao: url,
            PrefetchCount: 10,
            TempoLimiteOperacao: TimeSpan.FromSeconds(5),
            TempoLimiteConsumo: TimeSpan.FromSeconds(10),
            MaximoRetentativas: 3,
            IntervaloPollingOutbox: TimeSpan.FromMilliseconds(200),
            TamanhoLoteOutbox: 10);

        await using var manager = new RabbitMqConnectionManager(
            settings,
            NullLogger<RabbitMqConnectionManager>.Instance);

        Assert.True(await manager.EstaSaudavelAsync(CancellationToken.None));
        await manager.GarantirTopologiaAsync(CancellationToken.None);

        var mensagemId = Guid.NewGuid();
        var notaId = Guid.NewGuid();
        var evento = new BaixaEstoqueSolicitadaEvento(
            notaId,
            $"nf-impressao:{notaId:D}",
            [new BaixaEstoqueEventoItem(Guid.NewGuid(), 2)],
            $"itest-{mensagemId:N}",
            DateTimeOffset.UtcNow);

        await manager.PublicarEventoAsync(
            new PublicacaoAmqp(
                mensagemId,
                MessagingTopology.RkBaixaSolicitada,
                MessagingTopology.RkBaixaSolicitada,
                JsonSerializer.Serialize(evento),
                evento.CorrelationId,
                null,
                null),
            CancellationToken.None);

        var conexao = await manager.ObterConexaoAsync(CancellationToken.None);
        await using var canal = await conexao.CreateChannelAsync();
        var entrega = await canal.BasicGetAsync(MessagingTopology.FilaBaixaSolicitada, autoAck: true);
        Assert.NotNull(entrega);
        Assert.Equal(mensagemId.ToString("D"), entrega!.BasicProperties.MessageId);
    }
}
