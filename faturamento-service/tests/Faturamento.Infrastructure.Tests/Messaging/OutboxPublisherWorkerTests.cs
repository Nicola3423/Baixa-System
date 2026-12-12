using Faturamento.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faturamento.Infrastructure.Tests.Messaging;

public sealed class OutboxPublisherWorkerTests
{
    [Fact]
    public async Task ProcessarLoteAsync_PublicaRetentaEMarcaFalhaDefinitiva()
    {
        var store = new OutboxStoreFake();
        var publicador = new PublisherFake();
        var worker = new OutboxPublisherWorker(
            store,
            publicador,
            MessagingTestHelpers.CriarSettings(habilitado: true),
            NullLogger<OutboxPublisherWorker>.Instance);

        Assert.Equal(0, await worker.ProcessarLoteAsync(CancellationToken.None));

        var msg = MessagingTestHelpers.CriarOutboxPendente(tentativas: 0);
        store.Pendentes.Enqueue(msg);
        Assert.Equal(1, await worker.ProcessarLoteAsync(CancellationToken.None));
        Assert.Contains(msg.Id, store.Publicadas);

        publicador.Excecao = new IOException("broker down");
        store.Pendentes.Enqueue(MessagingTestHelpers.CriarOutboxPendente(tentativas: 0));
        Assert.Equal(0, await worker.ProcessarLoteAsync(CancellationToken.None));
        Assert.False(store.Falhas.Single().Definitiva);

        store.Pendentes.Enqueue(MessagingTestHelpers.CriarOutboxPendente(
            tentativas: OutboxPublisherWorker.MaximoTentativasOutbox - 1));
        Assert.Equal(0, await worker.ProcessarLoteAsync(CancellationToken.None));
        Assert.True(store.Falhas.Last().Definitiva);

        var desabilitado = new OutboxPublisherWorker(
            store,
            publicador,
            MessagingTestHelpers.CriarSettings(habilitado: false),
            NullLogger<OutboxPublisherWorker>.Instance);
        await desabilitado.StartAsync(CancellationToken.None);
        await desabilitado.StopAsync(CancellationToken.None);
    }
}
