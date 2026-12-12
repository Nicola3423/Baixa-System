using Estoque.Infrastructure.Messaging;

namespace Estoque.Infrastructure.Tests.Messaging;

public sealed class RabbitMqSettingsTests
{
    [Fact]
    public void DaConfiguracao_CarregaDefaultsEValidaLimitesEProducao()
    {
        var padraoDev = RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>()),
            ehProducao: false);

        Assert.True(padraoDev.Habilitado);
        Assert.Equal(RabbitMqSettings.StringConexaoPadraoLocal, padraoDev.StringConexao);
        Assert.Equal(RabbitMqSettings.PrefetchCountPadrao, padraoDev.PrefetchCount);
        Assert.Equal(TimeSpan.FromSeconds(10), padraoDev.TempoLimiteConsumo);
        Assert.Equal(3, padraoDev.MaximoRetentativas);

        var desabilitado = RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:Enabled"] = "false",
                ["RabbitMq:PrefetchCount"] = "25",
                ["RabbitMq:ConsumerTimeoutSeconds"] = "15",
                ["RabbitMq:MaxRetries"] = "4",
                ["RabbitMq:OutboxPollingIntervalMs"] = "250",
                ["RabbitMq:OutboxBatchSize"] = "50",
            }),
            ehProducao: true);

        Assert.False(desabilitado.Habilitado);
        Assert.Equal((ushort)25, desabilitado.PrefetchCount);
        Assert.Equal(TimeSpan.FromSeconds(15), desabilitado.TempoLimiteConsumo);
        Assert.Equal(4, desabilitado.MaximoRetentativas);
        Assert.Equal(TimeSpan.FromMilliseconds(250), desabilitado.IntervaloPollingOutbox);
        Assert.Equal(50, desabilitado.TamanhoLoteOutbox);

        var producaoValida = RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:ConnectionString"] = "amqps://svc_user:s3cr3t-str0ng-key@broker.example.com/korpo",
            }),
            ehProducao: true);

        Assert.True(producaoValida.Habilitado);
        Assert.StartsWith("amqps://", producaoValida.StringConexao, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>()),
            ehProducao: true));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:ConnectionString"] = "amqp://korpo:change-me-local@broker.example.com/",
            }),
            ehProducao: true));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:ConnectionString"] = "http://not-amqp.local",
            }),
            ehProducao: false));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:PrefetchCount"] = "0",
            }),
            ehProducao: false));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:MaxRetries"] = "99",
            }),
            ehProducao: false));
    }
}
