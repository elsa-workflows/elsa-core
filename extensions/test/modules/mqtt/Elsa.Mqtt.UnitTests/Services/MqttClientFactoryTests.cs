using Elsa.Mqtt.Options;
using Elsa.Mqtt.Services;
using MQTTnet;
using NSubstitute;
using MqttClientFactory = Elsa.Mqtt.Services.MqttClientFactory;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Elsa.Mqtt.UnitTests.Services;

public class MqttClientFactoryTests
{
    // ---------- CreateClientAsync ----------

    [Fact]
    public async Task CreateClientAsync_CachesAndReusesConnectedClient()
    {
        var isConnected = false;
        var client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(_ => isConnected);
        client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                isConnected = true;
                return Task.FromResult(new MqttClientConnectResult());
            });

        var createCount = 0;
        var options = new MqttOptions().AddDefaultConnection(new MqttConnectionOptions { Host = "localhost", Port = 1883 });
        using var factory = new MqttClientFactory(MsOptions.Create(options), () =>
        {
            createCount++;
            return client;
        });

        var first = await factory.CreateClientAsync();
        var second = await factory.CreateClientAsync();

        Assert.Same(client, first);
        Assert.Same(client, second);
        Assert.Equal(1, createCount);
        await client.Received(1).ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateClientAsync_ReconnectsExistingClient_WhenConnectionDrops()
    {
        var isConnected = false;
        var client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(_ => isConnected);
        client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                isConnected = true;
                return Task.FromResult(new MqttClientConnectResult());
            });

        var options = new MqttOptions().AddDefaultConnection(new MqttConnectionOptions { Host = "localhost", Port = 1883 });
        using var factory = new MqttClientFactory(MsOptions.Create(options), () => client);

        var first = await factory.CreateClientAsync();
        Assert.Same(client, first);

        // Simulate dropped broker connection.
        isConnected = false;

        var reconnected = await factory.CreateClientAsync();
        Assert.Same(client, reconnected);
        Assert.True(reconnected.IsConnected);
        await client.Received(2).ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateClientAsync_RecoversAfterTransientReconnectFailure()
    {
        var isConnected = false;
        var connectAttempt = 0;
        var client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(_ => isConnected);
        client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                connectAttempt++;
                if (connectAttempt == 2)
                {
                    return Task.FromException<MqttClientConnectResult>(new InvalidOperationException("Broker unavailable"));
                }

                isConnected = true;
                return Task.FromResult(new MqttClientConnectResult());
            });

        var options = new MqttOptions().AddDefaultConnection(new MqttConnectionOptions { Host = "localhost", Port = 1883 });
        using var factory = new MqttClientFactory(MsOptions.Create(options), () => client);

        // Initial connect succeeds.
        await factory.CreateClientAsync();

        // Connection drops while broker is down -> reconnect fails.
        isConnected = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.CreateClientAsync());

        // Broker comes back -> next call reconnects and succeeds.
        var recovered = await factory.CreateClientAsync();
        Assert.Same(client, recovered);
        Assert.True(recovered.IsConnected);
        await client.Received(3).ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateClientAsync_SerializesConcurrentReconnects_UnderPerConnectionLock()
    {
        var isConnected = false;
        var reconnectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReconnectToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectAttempts = 0;

        var client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(_ => isConnected);
        client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                var attempt = Interlocked.Increment(ref connectAttempts);
                if (attempt == 2)
                {
                    reconnectStarted.SetResult();
                    await allowReconnectToFinish.Task;
                }

                isConnected = true;
                return new MqttClientConnectResult();
            });

        var options = new MqttOptions().AddDefaultConnection(new MqttConnectionOptions { Host = "localhost", Port = 1883 });
        using var factory = new MqttClientFactory(MsOptions.Create(options), () => client);

        await factory.CreateClientAsync();
        isConnected = false;

        var firstReconnect = factory.CreateClientAsync();
        await reconnectStarted.Task;
        var secondReconnect = factory.CreateClientAsync();

        allowReconnectToFinish.SetResult();
        var results = await Task.WhenAll(firstReconnect, secondReconnect);

        Assert.Same(client, results[0]);
        Assert.Same(client, results[1]);
        Assert.Equal(2, connectAttempts);
    }

    [Fact]
    public async Task CreateClientAsync_EnforcesOptionsTimeout_WhenCallerTokenIsCancelable()
    {
        var client = Substitute.For<IMqttClient>();
        client.ConnectAsync(Arg.Any<MqttClientOptions>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                var ct = callInfo.Arg<CancellationToken>();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new MqttClientConnectResult();
            });

        var options = new MqttOptions().AddDefaultConnection(
            new MqttClientOptionsBuilder()
                .WithTcpServer("localhost", 1883)
                .WithTimeout(TimeSpan.FromMilliseconds(50))
                .Build());
        using var factory = new MqttClientFactory(MsOptions.Create(options), () => client);
        using var callerCts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => factory.CreateClientAsync(cancellationToken: callerCts.Token));
        Assert.False(callerCts.IsCancellationRequested);
    }

    // ---------- ResolveConnection ----------

    [Fact]
    public void ResolveConnection_ThrowsInvalidOperationException_WhenConnectionNotFound()
    {
        var options = new MqttOptions();
        var factory = new MqttClientFactory(MsOptions.Create(options));

        Assert.Throws<InvalidOperationException>(() => factory.ResolveConnection("non-existent"));
    }

    [Fact]
    public void ResolveConnection_UsesDefaultConnectionName_WhenNameIsNull()
    {
        var connectionOptions = new MqttConnectionOptions { Host = "localhost", Port = 1883 };
        var options = new MqttOptions().AddDefaultConnection(connectionOptions);
        var factory = new MqttClientFactory(MsOptions.Create(options));

        var result = factory.ResolveConnection(null);

        // Should not throw and should return the default connection's built options.
        Assert.NotNull(result);
    }

    [Fact]
    public void ResolveConnection_ReturnsOptions_ForNamedConnection()
    {
        var connectionOptions = new MqttConnectionOptions { Host = "broker.example.com", Port = 8883 };
        var options = new MqttOptions().AddConnection("remote", connectionOptions);
        var factory = new MqttClientFactory(MsOptions.Create(options));

        var result = factory.ResolveConnection("remote");

        Assert.NotNull(result);
    }

    [Fact]
    public void ResolveConnection_IsCaseInsensitive()
    {
        var connectionOptions = new MqttConnectionOptions { Host = "localhost", Port = 1883 };
        var options = new MqttOptions().AddConnection("MyBroker", connectionOptions);
        var factory = new MqttClientFactory(MsOptions.Create(options));

        // All of these should resolve to the same connection.
        Assert.NotNull(factory.ResolveConnection("mybroker"));
        Assert.NotNull(factory.ResolveConnection("MYBROKER"));
        Assert.NotNull(factory.ResolveConnection("MyBroker"));
    }

    [Fact]
    public void ResolveConnection_ErrorMessage_ContainsConnectionName()
    {
        var options = new MqttOptions();
        var factory = new MqttClientFactory(MsOptions.Create(options));

        var ex = Assert.Throws<InvalidOperationException>(() => factory.ResolveConnection("missing-broker"));

        Assert.Contains("missing-broker", ex.Message);
    }
}
