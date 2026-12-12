using System.Text.Json;
using Faturamento.Domain.Common;
using Faturamento.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Faturamento.Infrastructure.Tests.Messaging;

public sealed class ResultadoBaixaConsumerTests
{
    [Fact]
    public async Task ResultadoBaixaEventoProcessor_CobreConfirmacaoRejeicaoDuplicadaRetryTimeoutEDlq()
    {
        var handler = new ResultadoHandlerFake();
        var processor = new ResultadoBaixaEventoProcessor(
            handler,
            MessagingTestHelpers.CriarSettings(
                habilitado: true,
                timeoutConsumo: TimeSpan.FromMilliseconds(150)),
            NullLogger<ResultadoBaixaEventoProcessor>.Instance);

        var confirmado = JsonSerializer.Serialize(
            new BaixaEstoqueConfirmadaEvento(
                Guid.NewGuid(),
                false,
                [new BaixaEstoqueItemConfirmado(Guid.NewGuid(), 8, 2)],
                "corr-ok",
                DateTimeOffset.UtcNow),
            MessagingTestHelpers.OpcoesJson);

        var rejeitado = JsonSerializer.Serialize(
            new BaixaEstoqueRejeitadaEvento(
                Guid.NewGuid(),
                "produto.insufficient_stock",
                "Saldo insuficiente",
                "corr-rej",
                DateTimeOffset.UtcNow),
            MessagingTestHelpers.OpcoesJson);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Processada);
        Assert.Equal(
            AcaoConsumo.Confirmar,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado),
                CancellationToken.None)).Acao);

        Assert.Equal(
            AcaoConsumo.Confirmar,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaRejeitada, rejeitado),
                CancellationToken.None)).Acao);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Duplicada);
        Assert.Equal(
            AcaoConsumo.Duplicada,
            (await processor.ProcessarAsync(
                MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado),
                CancellationToken.None)).Acao);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.FalhaTransitoria, "database.unavailable");
        var r1 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado, 0),
            CancellationToken.None);
        Assert.Equal("faturamento.baixa.resultado.retry.1s", r1.FilaDestino);
        var r2 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado, 1),
            CancellationToken.None);
        Assert.Equal("faturamento.baixa.resultado.retry.5s", r2.FilaDestino);
        var r3 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado, 2),
            CancellationToken.None);
        Assert.Equal("faturamento.baixa.resultado.retry.30s", r3.FilaDestino);
        var dlq = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado, 3),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.EnviarDlq, dlq.Acao);
        Assert.Equal("faturamento.baixa.resultado.dlq", dlq.FilaDestino);

        handler.Atraso = TimeSpan.FromSeconds(2);
        var timeout = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, confirmado, 0),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Retentar, timeout.Acao);
        Assert.Equal("consumer_timeout", timeout.Motivo);
        handler.Atraso = TimeSpan.Zero;

        Assert.Equal("invalid_message_id", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega("bad", MessagingTopology.RkBaixaConfirmada, confirmado),
            CancellationToken.None)).Motivo);
        Assert.Equal("invalid_json", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, "{bad"),
            CancellationToken.None)).Motivo);
        Assert.Equal("unsupported_event_type", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), "evento.desconhecido", confirmado),
            CancellationToken.None)).Motivo);
        Assert.Equal("invalid_payload", (await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(
                Guid.NewGuid().ToString("D"),
                MessagingTopology.RkBaixaRejeitada,
                JsonSerializer.Serialize(new BaixaEstoqueRejeitadaEvento(Guid.Empty, "e", "m", "c", DateTimeOffset.UtcNow), MessagingTestHelpers.OpcoesJson)),
            CancellationToken.None)).Motivo);
    }

    [Fact]
    public async Task NpgsqlResultadoBaixaEventoHandler_MapeiaSucessoDuplicadaTransitorioEDeterministico()
    {
        var repo = new RepositorioAssincronoStub();
        var handler = new NpgsqlResultadoBaixaEventoHandler(repo);
        var confirmacao = new BaixaEstoqueConfirmadaEvento(Guid.NewGuid(), false, [], "c", DateTimeOffset.UtcNow);
        var rejeicao = new BaixaEstoqueRejeitadaEvento(Guid.NewGuid(), "produto.insufficient_stock", "Sem saldo", "c", DateTimeOffset.UtcNow);

        repo.Resultado = Resultado<bool>.Sucesso(true);
        Assert.Equal(
            StatusProcessamentoResultado.Processada,
            (await handler.ProcessarConfirmacaoAsync(Guid.NewGuid(), confirmacao, "c", null, null, CancellationToken.None)).Status);

        repo.Resultado = Resultado<bool>.Sucesso(false);
        Assert.Equal(
            StatusProcessamentoResultado.Duplicada,
            (await handler.ProcessarRejeicaoAsync(Guid.NewGuid(), rejeicao, "c", CancellationToken.None)).Status);

        repo.Resultado = Resultado<bool>.Falha(ErrosDominio.BancoIndisponivel);
        Assert.Equal(
            StatusProcessamentoResultado.FalhaTransitoria,
            (await handler.ProcessarConfirmacaoAsync(Guid.NewGuid(), confirmacao, "c", null, null, CancellationToken.None)).Status);

        repo.Resultado = Resultado<bool>.Falha(ErrosDominio.NotaNaoEncontrada);
        Assert.Equal(
            StatusProcessamentoResultado.Processada,
            (await handler.ProcessarConfirmacaoAsync(Guid.NewGuid(), confirmacao, "c", null, null, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task FaturamentoRabbitMqConsumerWorker_DespachaAckDuplicadaRetryDlqENack()
    {
        var handler = new ResultadoHandlerFake();
        var settings = MessagingTestHelpers.CriarSettings(habilitado: false);
        var processor = new ResultadoBaixaEventoProcessor(
            handler,
            settings,
            NullLogger<ResultadoBaixaEventoProcessor>.Instance);
        var publicador = new PublisherFake();
        await using var manager = new RabbitMqConnectionManager(
            settings,
            NullLogger<RabbitMqConnectionManager>.Instance);

        var worker = new FaturamentoRabbitMqConsumerWorker(
            manager,
            new ScopeFactoryFake(processor),
            settings,
            NullLogger<FaturamentoRabbitMqConsumerWorker>.Instance,
            publicador);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        var corpo = JsonSerializer.Serialize(
            new BaixaEstoqueConfirmadaEvento(Guid.NewGuid(), false, [], "corr-fat", DateTimeOffset.UtcNow),
            MessagingTestHelpers.OpcoesJson);

        var acks = 0;
        var nacks = 0;
        ValueTask Ack(CancellationToken _)
        {
            acks++;
            return ValueTask.CompletedTask;
        }

        ValueTask Nack(CancellationToken _)
        {
            nacks++;
            return ValueTask.CompletedTask;
        }

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Processada);
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, corpo),
            "corr-fat",
            Ack,
            Nack,
            CancellationToken.None);
        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.Duplicada);
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, corpo),
            "corr-fat",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(2, acks);

        handler.Resultado = new ResultadoProcessamentoEvento(StatusProcessamentoResultado.FalhaTransitoria, "db_down");
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, corpo, 0),
            "corr-fat",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(3, acks);
        Assert.Equal(MessagingTopology.ExchangeRetry, publicador.UltimaExchange);
        Assert.Equal("faturamento.baixa.resultado.retry.1s", publicador.UltimaRoutingKey);

        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega("bad-guid", MessagingTopology.RkBaixaConfirmada, corpo),
            "corr-fat",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(4, acks);
        Assert.Equal(MessagingTopology.ExchangeDlx, publicador.UltimaExchange);
        Assert.Equal("faturamento.baixa.resultado.dlq", publicador.UltimaRoutingKey);

        publicador.Excecao = new IOException("broker down");
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), MessagingTopology.RkBaixaConfirmada, corpo, 0),
            "corr-fat",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(1, nacks);
    }
}
