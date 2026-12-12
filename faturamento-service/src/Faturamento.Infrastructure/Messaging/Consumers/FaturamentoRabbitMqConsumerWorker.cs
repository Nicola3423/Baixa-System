using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Faturamento.Infrastructure.Messaging;

public sealed class FaturamentoRabbitMqConsumerWorker : RabbitMqConsumerWorkerBase
{
    public FaturamentoRabbitMqConsumerWorker(
        RabbitMqConnectionManager gerenciadorConexao,
        IServiceScopeFactory fabricaEscopos,
        RabbitMqSettings configuracoes,
        ILogger<FaturamentoRabbitMqConsumerWorker> logger,
        IRabbitMqPublisher? publicador = null)
        : base(gerenciadorConexao, fabricaEscopos, configuracoes, logger, publicador)
    {
    }

    protected override string FilaPrincipal => MessagingTopology.FilaBaixaResultado;

    protected override Task<DecisaoConsumo> ProcessarNoEscopoAsync(
        IServiceProvider provedor,
        MensagemEntregue mensagemEntregue,
        CancellationToken cancellationToken) =>
        provedor.GetRequiredService<ResultadoBaixaEventoProcessor>()
            .ProcessarAsync(mensagemEntregue, cancellationToken);
}
