using Elsa.ServiceBus.Rebus.RabbitMq.Configurators;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;
using Rebus.Activation;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.UnitTests.RabbitMq;

public class RebusRabbitMqTransportConfiguratorTests
{
    private const string ConnectionString = "amqp://guest:guest@localhost:5672/";

    [Fact]
    public void Configure_RegistersTheTransportWithoutConnecting()
    {
        var options = new RebusRabbitMqOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Record.Exception(() => Configure.With(activator)
            .Transport(t => RebusRabbitMqTransportConfigurator.Configure(t, "shared.shell-a.work", options, 5)));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Configure_WithoutConnectionString_ThrowsWithAClearMessage(string? connectionString)
    {
        var options = new RebusRabbitMqOptions { ConnectionString = connectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => RebusRabbitMqTransportConfigurator.Configure(t, "work", options, 5)));

        Assert.Contains(nameof(RebusRabbitMqOptions.ConnectionString), exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Configure_WithoutInputQueueName_Throws(string? inputQueueName)
    {
        var options = new RebusRabbitMqOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        Assert.ThrowsAny<ArgumentException>(() => Configure.With(activator)
            .Transport(t => RebusRabbitMqTransportConfigurator.Configure(t, inputQueueName!, options, 5)));
    }

    [Fact]
    public void ConfigureBroadcast_RegistersTheTransportWithoutConnecting()
    {
        var options = new RebusRabbitMqOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Record.Exception(() => Configure.With(activator)
            .Transport(t => RebusRabbitMqTransportConfigurator.ConfigureBroadcast(t, "shared.shell-a.broadcast.instance", options)));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ConfigureBroadcast_WithoutConnectionString_ThrowsWithAClearMessage(string? connectionString)
    {
        var options = new RebusRabbitMqOptions { ConnectionString = connectionString };
        using var activator = new BuiltinHandlerActivator();

        var exception = Assert.Throws<InvalidOperationException>(() => Configure.With(activator)
            .Transport(t => RebusRabbitMqTransportConfigurator.ConfigureBroadcast(t, "broadcast", options)));

        Assert.Contains(nameof(RebusRabbitMqOptions.ConnectionString), exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ConfigureBroadcast_WithoutQueueName_Throws(string? queueName)
    {
        var options = new RebusRabbitMqOptions { ConnectionString = ConnectionString };
        using var activator = new BuiltinHandlerActivator();

        Assert.ThrowsAny<ArgumentException>(() => Configure.With(activator)
            .Transport(t => RebusRabbitMqTransportConfigurator.ConfigureBroadcast(t, queueName!, options)));
    }

    [Fact]
    public void QuorumQueueArguments_OnlyDeclareTheQueueType()
    {
        var arguments = RebusRabbitMqTransportConfigurator.QuorumQueueArguments();

        // x-delivery-limit must stay out: RabbitMQ rejects a redeclaration whose queue arguments differ.
        Assert.Equal(new Dictionary<string, object> { ["x-queue-type"] = "quorum" }, arguments);
    }
}
