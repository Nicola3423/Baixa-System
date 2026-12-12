using Estoque.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Estoque.Infrastructure.Tests.Messaging;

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

        var msgOk = MessagingTestHelpers.CriarOutboxPendente(tentativas: 0);
        store.Pendentes.Enqueue(msgOk);
        var publicadas = await worker.ProcessarLoteAsync(CancellationToken.None);
        Assert.Equal(1, publicadas);
        Assert.Contains(msgOk.Id, store.Publicadas);
        Assert.Single(publicador.Publicacoes);

        publicador.ExcecaoALancar = new IOException("broker indisponivel");
        var msgRetry = MessagingTestHelpers.CriarOutboxPendente(tentativas: 1);
        store.Pendentes.Enqueue(msgRetry);
        Assert.Equal(0, await worker.ProcessarLoteAsync(CancellationToken.None));
        var falhaRetry = Assert.Single(store.Falhas);
        Assert.Equal(2, falhaRetry.Tentativa);
        Assert.False(falhaRetry.Definitiva);

        var msgDefinitiva = MessagingTestHelpers.CriarOutboxPendente(
            tentativas: OutboxPublisherWorker.MaximoTentativasOutbox - 1);
        store.Pendentes.Enqueue(msgDefinitiva);
        Assert.Equal(0, await worker.ProcessarLoteAsync(CancellationToken.None));
        Assert.True(store.Falhas.Last().Definitiva);

        var workerDesabilitado = new OutboxPublisherWorker(
            store,
            publicador,
            MessagingTestHelpers.CriarSettings(habilitado: false),
            NullLogger<OutboxPublisherWorker>.Instance);
        await workerDesabilitado.StartAsync(CancellationToken.None);
        await workerDesabilitado.StopAsync(CancellationToken.None);
    }
}
