using Faturamento.Infrastructure.Messaging;

namespace Faturamento.Infrastructure.Tests.Messaging;

public sealed class RabbitMqSettingsTests
{
    [Fact]
    public void DaConfiguracao_ValidaDefaultsProducaoELimites()
    {
        var padraoDev = RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>()),
            ehProducao: false);

        Assert.True(padraoDev.Habilitado);
        Assert.Equal(RabbitMqSettings.StringConexaoPadraoLocal, padraoDev.StringConexao);
        Assert.Equal(RabbitMqSettings.PrefetchCountPadrao, padraoDev.PrefetchCount);

        var desabilitado = RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:Enabled"] = "false",
                ["RabbitMq:PrefetchCount"] = "20",
                ["RabbitMq:ConsumerTimeoutSeconds"] = "12",
                ["RabbitMq:MaxRetries"] = "4",
                ["RabbitMq:OutboxPollingIntervalMs"] = "200",
                ["RabbitMq:OutboxBatchSize"] = "40",
            }),
            ehProducao: true);

        Assert.False(desabilitado.Habilitado);
        Assert.Equal((ushort)20, desabilitado.PrefetchCount);
        Assert.Equal(TimeSpan.FromSeconds(12), desabilitado.TempoLimiteConsumo);
        Assert.Equal(4, desabilitado.MaximoRetentativas);

        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>()),
            ehProducao: true));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:ConnectionString"] = "amqp://guest:guest@broker.example.com/",
            }),
            ehProducao: true));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:ConnectionString"] = "https://invalid.example.com/",
            }),
            ehProducao: false));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:PrefetchCount"] = "9999",
            }),
            ehProducao: false));
        Assert.Throws<InvalidOperationException>(() => RabbitMqSettings.DaConfiguracao(
            MessagingTestHelpers.CriarConfiguracao(new Dictionary<string, string?>
            {
                ["RabbitMq:ConsumerTimeoutSeconds"] = "0",
            }),
            ehProducao: false));
    }
}
