using System.Text.Json;
using Faturamento.Domain.Common;
using Faturamento.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faturamento.Infrastructure.Tests.Messaging;

public sealed class ProdutoCatalogoConsumerTests
{
    [Fact]
    public async Task ProdutoCatalogoEventoProcessor_CobreCriacaoAtualizacaoRemocaoDuplicadaRetryTimeoutEPoison()
    {
        var handler = new ProdutoCatalogoHandlerFake();
        var processor = new ProdutoCatalogoEventoProcessor(
            handler,
            MessagingTestHelpers.CriarSettings(
                habilitado: true,
                timeoutConsumo: TimeSpan.FromMilliseconds(150)),
            NullLogger<ProdutoCatalogoEventoProcessor>.Instance);

        var evento = new ProdutoDominioEvento(
            Guid.NewGuid(),
            "SKU-CQRS-1",
            "Produto CQRS",
            10,
            1,
            "CREATED",
            "corr-cat",
            DateTimeOffset.UtcNow);
        var corpo = JsonSerializer.Serialize(evento, MessagingTestHelpers.OpcoesJson);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Processada);
        Assert.Equal(
            AcaoConsumo.Confirmar,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo),
                CancellationToken.None)).Acao);
        Assert.Equal(
            AcaoConsumo.Confirmar,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoAtualizado, corpo),
                CancellationToken.None)).Acao);
        Assert.Equal(
            AcaoConsumo.Confirmar,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoRemovido, corpo),
                CancellationToken.None)).Acao);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Duplicada);
        Assert.Equal(
            AcaoConsumo.Duplicada,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo),
                CancellationToken.None)).Acao);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.FalhaTransitoria, "database.unavailable");
        var r1 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo, 0),
            CancellationToken.None);
        Assert.Equal("faturamento.produtos.catalogo.retry.1s", r1.FilaDestino);
        var r2 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo, 1),
            CancellationToken.None);
        Assert.Equal("faturamento.produtos.catalogo.retry.5s", r2.FilaDestino);
        var r3 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo, 2),
            CancellationToken.None);
        Assert.Equal("faturamento.produtos.catalogo.retry.30s", r3.FilaDestino);
        var dlq = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo, 3),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.EnviarDlq, dlq.Acao);
        Assert.Equal("faturamento.produtos.catalogo.dlq", dlq.FilaDestino);

        handler.Atraso = TimeSpan.FromSeconds(2);
        var timeout = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo, 0),
            CancellationToken.None);
        Assert.Equal("consumer_timeout", timeout.Motivo);
        handler.Atraso = TimeSpan.Zero;

        handler.Excecao = new InvalidOperationException("boom");
        var erro = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo, 0),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Retentar, erro.Acao);
        handler.Excecao = null;

        Assert.Equal("invalid_message_id", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega("bad", MessagingTopology.RkProdutoCriado, corpo),
            CancellationToken.None)).Motivo);
        Assert.Equal("unsupported_event_type", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), "evento.invalido", corpo),
            CancellationToken.None)).Motivo);
        Assert.Equal("invalid_json", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, "{bad"),
            CancellationToken.None)).Motivo);
        Assert.Equal("invalid_payload", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(
                Guid.NewGuid().ToString("D"),
                MessagingTopology.RkProdutoCriado,
                JsonSerializer.Serialize(evento with { Versao = 0 }, MessagingTestHelpers.OpcoesJson)),
            CancellationToken.None)).Motivo);
    }

    [Fact]
    public async Task NpgsqlProdutoCatalogoEventoHandler_MapeiaAtivoInativoDuplicadaETransitorio()
    {
        var repo = new ProdutoCatalogoRepositoryStub();
        var handler = new NpgsqlProdutoCatalogoEventoHandler(repo);
        var evento = new ProdutoDominioEvento(
            Guid.NewGuid(),
            " SKU-1 ",
            " Produto 1 ",
            5,
            2,
            "UPDATED",
            "corr-1",
            DateTimeOffset.UtcNow);

        repo.ResultadoAplicacao = Resultado<bool>.Sucesso(true);
        var atualizado = await handler.ProcessarAsync(
            Guid.NewGuid(),
            MessagingTopology.RkProdutoAtualizado,
            evento,
            "corr-1",
            CancellationToken.None);
        Assert.Equal(StatusProcessamentoResultado.Processada, atualizado.Status);
        Assert.True(repo.UltimoAtivo);
        Assert.Equal("SKU-1", repo.UltimoCodigo);

        var removido = await handler.ProcessarAsync(
            Guid.NewGuid(),
            MessagingTopology.RkProdutoRemovido,
            evento with { Acao = "DELETED" },
            "corr-1",
            CancellationToken.None);
        Assert.Equal(StatusProcessamentoResultado.Processada, removido.Status);
        Assert.False(repo.UltimoAtivo);

        repo.ResultadoAplicacao = Resultado<bool>.Sucesso(false);
        var dup = await handler.ProcessarAsync(
            Guid.NewGuid(),
            MessagingTopology.RkProdutoCriado,
            evento,
            "corr-1",
            CancellationToken.None);
        Assert.Equal(StatusProcessamentoResultado.Duplicada, dup.Status);

        repo.ResultadoAplicacao = Resultado<bool>.Falha(ErrosDominio.BancoIndisponivel);
        var transitorio = await handler.ProcessarAsync(
            Guid.NewGuid(),
            MessagingTopology.RkProdutoCriado,
            evento,
            "corr-1",
            CancellationToken.None);
        Assert.Equal(StatusProcessamentoResultado.FalhaTransitoria, transitorio.Status);

        repo.ResultadoAplicacao = Resultado<bool>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        var deterministico = await handler.ProcessarAsync(
            Guid.NewGuid(),
            MessagingTopology.RkProdutoCriado,
            evento,
            "corr-1",
            CancellationToken.None);
        Assert.Equal(StatusProcessamentoResultado.Processada, deterministico.Status);
    }

    [Fact]
    public async Task ProdutoCatalogoRabbitMqConsumerWorker_DespachaEntregaCorretamente()
    {
        var handler = new ProdutoCatalogoHandlerFake();
        var settings = MessagingTestHelpers.CriarSettings(habilitado: false);
        var processor = new ProdutoCatalogoEventoProcessor(
            handler,
            settings,
            NullLogger<ProdutoCatalogoEventoProcessor>.Instance);
        var publicador = new PublisherFake();
        await using var manager = new RabbitMqConnectionManager(
            settings,
            NullLogger<RabbitMqConnectionManager>.Instance);

        var worker = new ProdutoCatalogoRabbitMqConsumerWorker(
            manager,
            new ScopeFactoryFake(processor),
            settings,
            NullLogger<ProdutoCatalogoRabbitMqConsumerWorker>.Instance,
            publicador);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        var corpo = JsonSerializer.Serialize(
            new ProdutoDominioEvento(Guid.NewGuid(), "SKU-W", "Worker", 1, 1, "CREATED", "c", DateTimeOffset.UtcNow),
            MessagingTestHelpers.OpcoesJson);

        var acks = 0;
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkProdutoCriado, corpo),
            "c",
            _ =>
            {
                acks++;
                return ValueTask.CompletedTask;
            },
            _ => ValueTask.CompletedTask,
            CancellationToken.None);
        Assert.Equal(1, acks);
    }
}
