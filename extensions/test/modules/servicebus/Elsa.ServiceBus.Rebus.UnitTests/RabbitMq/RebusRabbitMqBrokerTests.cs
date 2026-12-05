using Elsa.Extensions;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;
using RabbitMQ.Client;
using Rebus.Activation;
using Rebus.Bus;
using Rebus.Config;
using Testcontainers.RabbitMq;

namespace Elsa.ServiceBus.Rebus.UnitTests.RabbitMq;

/// <summary>
/// Runs the transport configuration against a real RabbitMQ broker started by Testcontainers, like the other container-backed
/// tests in this repository.
/// </summary>
public sealed class RebusRabbitMqBrokerTests : IAsyncLifetime
{
    private readonly RabbitMqContainer _container = new RabbitMqBuilder().WithImage("rabbitmq:4.1-management").Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    [Fact]
    public async Task Bus_DeclaresTheInputQueueUnderTheGivenName()
    {
        const string queue = "shared.shell-a.work";

        using var bus = StartBus(queue, maxDeliveryAttempts: 5);

        await AssertQueueExistsAsync(queue);
    }

    [Fact]
    public async Task Redeclaring_TheQueueWithAChangedMaxDeliveryAttempts_DoesNotFailTheBusStart()
    {
        const string queue = "shared.shell-a.redeclared";
        StartBus(queue, maxDeliveryAttempts: 3).Dispose();

        // The broker rejects a declaration whose queue arguments differ from the existing queue, and Rebus keeps retrying a
        // failed declaration for a minute before Start throws. The delivery limit therefore must not be a queue argument.
        var exception = Record.Exception(() => StartBus(queue, maxDeliveryAttempts: 5).Dispose());

        Assert.Null(exception);
        await AssertQueueExistsAsync(queue);
    }

    private IBus StartBus(string queue, int maxDeliveryAttempts)
    {
        var rebusOptions = new RebusOptions { MaxDeliveryAttempts = maxDeliveryAttempts }
            .UseRabbitMq(new RebusRabbitMqOptions { ConnectionString = _container.GetConnectionString() });
        var activator = new BuiltinHandlerActivator();

        return Configure.With(activator)
            .Transport(t => rebusOptions.ConfigureTransport!(t, queue))
            .Start();
    }

    private async Task AssertQueueExistsAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_container.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        var declared = await channel.QueueDeclarePassiveAsync(queue);

        Assert.Equal(queue, declared.QueueName);
    }
}
