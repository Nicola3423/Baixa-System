using System.Text.Json;
using Estoque.Domain.Common;
using Estoque.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Estoque.Infrastructure.Tests.Messaging;

public sealed class BaixaEstoqueConsumerTests
{
    [Fact]
    public async Task BaixaEstoqueEventoProcessor_CobreConfirmacaoDuplicadaRetryTimeoutEPoisonMessage()
    {
        var handler = new EstoqueBaixaHandlerFake();
        var settings = MessagingTestHelpers.CriarSettings(
            habilitado: true,
            timeoutConsumo: TimeSpan.FromMilliseconds(150));
        var processor = new BaixaEstoqueEventoProcessor(
            handler,
            settings,
            NullLogger<BaixaEstoqueEventoProcessor>.Instance);

        var evento = new BaixaEstoqueSolicitadaEvento(
            Guid.NewGuid(),
            $"nf-impressao:{Guid.NewGuid():D}",
            [new BaixaEstoqueEventoItem(Guid.NewGuid(), 2)],
            "corr-proc",
            DateTimeOffset.UtcNow);
        var corpoValido = JsonSerializer.Serialize(evento, MessagingTestHelpers.OpcoesJson);

        handler.Resultado = new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Processada);
        var ok = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Confirmar, ok.Acao);

        handler.Resultado = new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Duplicada);
        var dup = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Duplicada, dup.Acao);

        handler.Resultado = new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.FalhaTransitoria, "database.unavailable");
        var r1 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 0),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Retentar, r1.Acao);
        Assert.Equal("estoque.baixa.solicitada.retry.1s", r1.FilaDestino);
        Assert.Equal(1, r1.ProximaTentativa);

        var r2 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 1),
            CancellationToken.None);
        Assert.Equal("estoque.baixa.solicitada.retry.5s", r2.FilaDestino);
        Assert.Equal(2, r2.ProximaTentativa);

        var r3 = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 2),
            CancellationToken.None);
        Assert.Equal("estoque.baixa.solicitada.retry.30s", r3.FilaDestino);
        Assert.Equal(3, r3.ProximaTentativa);

        var dlqRetries = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 3),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.EnviarDlq, dlqRetries.Acao);
        Assert.Equal("estoque.baixa.solicitada.dlq", dlqRetries.FilaDestino);

        handler.Atraso = TimeSpan.FromSeconds(2);
        var timeout = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 0),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Retentar, timeout.Acao);
        Assert.Equal("consumer_timeout", timeout.Motivo);
        handler.Atraso = TimeSpan.Zero;

        handler.Excecao = new InvalidOperationException("erro inesperado");
        var erroInesperado = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 0),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.Retentar, erroInesperado.Acao);
        handler.Excecao = null;

        var idInvalido = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega("nao-guid", corpoValido),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.EnviarDlq, idInvalido.Acao);
        Assert.Equal("invalid_message_id", idInvalido.Motivo);

        var jsonInvalido = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), "{invalido"),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.EnviarDlq, jsonInvalido.Acao);
        Assert.Equal("invalid_json", jsonInvalido.Motivo);

        var payloadInvalido = await processor.ProcessarAsync(
            MessagingTestHelpers.CriarEntrega(
                Guid.NewGuid().ToString("D"),
                JsonSerializer.Serialize(evento with { OperacaoId = Guid.Empty }, MessagingTestHelpers.OpcoesJson)),
            CancellationToken.None);
        Assert.Equal(AcaoConsumo.EnviarDlq, payloadInvalido.Acao);
        Assert.Equal("invalid_payload", payloadInvalido.Motivo);
    }

    [Fact]
    public async Task EstoqueRabbitMqConsumerWorker_DespachaAckDuplicadaRetryDlqENack()
    {
        var handler = new EstoqueBaixaHandlerFake();
        var settings = MessagingTestHelpers.CriarSettings(habilitado: false);
        var processor = new BaixaEstoqueEventoProcessor(
            handler,
            settings,
            NullLogger<BaixaEstoqueEventoProcessor>.Instance);
        var publicador = new PublisherFake();
        await using var manager = new RabbitMqConnectionManager(
            settings,
            NullLogger<RabbitMqConnectionManager>.Instance);

        var worker = new EstoqueRabbitMqConsumerWorker(
            manager,
            new ScopeFactoryFake(processor),
            settings,
            NullLogger<EstoqueRabbitMqConsumerWorker>.Instance,
            publicador);

        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);

        var corpoValido = JsonSerializer.Serialize(
            new BaixaEstoqueSolicitadaEvento(
                Guid.NewGuid(),
                $"nf-impressao:{Guid.NewGuid():D}",
                [new BaixaEstoqueEventoItem(Guid.NewGuid(), 1)],
                "corr-disp",
                DateTimeOffset.UtcNow),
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

        handler.Resultado = new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Processada);
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido),
            "corr-disp",
            Ack,
            Nack,
            CancellationToken.None);
        handler.Resultado = new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.Duplicada);
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido),
            "corr-disp",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(2, acks);

        handler.Resultado = new ResultadoProcessamentoBaixa(StatusProcessamentoBaixa.FalhaTransitoria, "db_down");
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 0),
            "corr-disp",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(3, acks);
        Assert.Equal(MessagingTopology.ExchangeRetry, publicador.UltimaExchange);
        Assert.Equal("estoque.baixa.solicitada.retry.1s", publicador.UltimaRoutingKey);

        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega("not-a-guid", corpoValido),
            "corr-disp",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(4, acks);
        Assert.Equal(MessagingTopology.ExchangeDlx, publicador.UltimaExchange);
        Assert.Equal("estoque.baixa.solicitada.dlq", publicador.UltimaRoutingKey);

        publicador.ExcecaoALancar = new IOException("broker fail");
        await worker.DespacharEntregaAsync(
            MessagingTestHelpers.CriarEntrega(Guid.NewGuid().ToString("D"), corpoValido, retryCount: 0),
            "corr-disp",
            Ack,
            Nack,
            CancellationToken.None);
        Assert.Equal(1, nacks);
    }

    [Fact]
    public void EfEstoqueBaixaEventoHandler_NormalizaItensEClassificaFalhasTransitorias()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var opId = Guid.NewGuid();

        var ok = EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(
            opId,
            $"nf-impressao:{opId:D}",
            [new BaixaEstoqueEventoItem(p2, 2), new BaixaEstoqueEventoItem(p1, 1), new BaixaEstoqueEventoItem(p2, 3)],
            "c",
            DateTimeOffset.UtcNow));
        Assert.True(ok.EhSucesso);
        Assert.Equal(2, ok.Valor!.Count);
        Assert.Equal(5, ok.Valor.Single(i => i.ProdutoId == p2).Quantidade);

        Assert.True(EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(Guid.Empty, "k", [], "c", DateTimeOffset.UtcNow)).EhFalha);
        Assert.True(EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(opId, " ", [], "c", DateTimeOffset.UtcNow)).EhFalha);
        Assert.True(EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(opId, "k", [], "c", DateTimeOffset.UtcNow)).EhFalha);
        Assert.True(EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(opId, "k", [new BaixaEstoqueEventoItem(Guid.Empty, 1)], "c", DateTimeOffset.UtcNow)).EhFalha);
        Assert.True(EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(opId, "k", [new BaixaEstoqueEventoItem(p1, 0)], "c", DateTimeOffset.UtcNow)).EhFalha);
        Assert.True(EfEstoqueBaixaEventoHandler.NormalizarItens(new BaixaEstoqueSolicitadaEvento(opId, "k", [new BaixaEstoqueEventoItem(p1, int.MaxValue), new BaixaEstoqueEventoItem(p1, 1)], "c", DateTimeOffset.UtcNow)).EhFalha);

        Assert.True(EfEstoqueBaixaEventoHandler.EhFalhaTransitoria(ErrosDominio.BancoIndisponivel));
        Assert.True(EfEstoqueBaixaEventoHandler.EhFalhaTransitoria(ErrosDominio.IdempotenciaEmAndamento));
        Assert.False(EfEstoqueBaixaEventoHandler.EhFalhaTransitoria(ErrosDominio.SaldoInsuficiente));

        Assert.True(EfEstoqueBaixaEventoHandler.EhExcecaoTransitoria(new TimeoutException()));
        Assert.False(EfEstoqueBaixaEventoHandler.EhExcecaoTransitoria(new InvalidOperationException()));
    }
}
