using System.Text.Json;
using Estoque.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Estoque.Infrastructure.IntegrationTests;

public sealed class RabbitMqIntegrationTests
{
    [RabbitMqFact]
    public async Task RabbitMqConnectionManager_DeclaraTopologiaEPublicaComPublisherConfirms()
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
        var evento = new BaixaEstoqueConfirmadaEvento(
            Guid.NewGuid(),
            Reexecutado: false,
            [new BaixaEstoqueItemConfirmado(Guid.NewGuid(), 9, 2)],
            $"itest-{mensagemId:N}",
            DateTimeOffset.UtcNow);

        await manager.PublicarEventoAsync(
            new PublicacaoAmqp(
                mensagemId,
                MessagingTopology.RkBaixaConfirmada,
                MessagingTopology.RkBaixaConfirmada,
                JsonSerializer.Serialize(evento),
                evento.CorrelationId,
                null,
                null),
            CancellationToken.None);

        var conexao = await manager.ObterConexaoAsync(CancellationToken.None);
        await using var canal = await conexao.CreateChannelAsync();
        var entrega = await canal.BasicGetAsync(MessagingTopology.FilaBaixaResultado, autoAck: true);
        Assert.NotNull(entrega);
        Assert.Equal(mensagemId.ToString("D"), entrega!.BasicProperties.MessageId);
        Assert.Equal(evento.CorrelationId, entrega.BasicProperties.CorrelationId);
    }
}
