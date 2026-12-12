using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Faturamento.Infrastructure.Messaging;

public sealed class ProdutoCatalogoRabbitMqConsumerWorker : RabbitMqConsumerWorkerBase
{
    public ProdutoCatalogoRabbitMqConsumerWorker(
        RabbitMqConnectionManager gerenciadorConexao,
        IServiceScopeFactory fabricaEscopos,
        RabbitMqSettings configuracoes,
        ILogger<ProdutoCatalogoRabbitMqConsumerWorker> logger,
        IRabbitMqPublisher? publicador = null)
        : base(gerenciadorConexao, fabricaEscopos, configuracoes, logger, publicador)
    {
    }

    protected override string FilaPrincipal => MessagingTopology.FilaProdutosCatalogo;

    protected override Task<DecisaoConsumo> ProcessarNoEscopoAsync(
        IServiceProvider provedor,
        MensagemEntregue mensagemEntregue,
        CancellationToken cancellationToken) =>
        provedor.GetRequiredService<ProdutoCatalogoEventoProcessor>()
            .ProcessarAsync(mensagemEntregue, cancellationToken);
}
