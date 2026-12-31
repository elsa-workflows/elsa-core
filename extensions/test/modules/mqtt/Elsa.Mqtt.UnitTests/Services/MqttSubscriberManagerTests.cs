using System.Collections.Concurrent;
using Elsa.Mqtt.Contracts;
using Elsa.Mqtt.Options;
using Elsa.Mqtt.Services;
using Elsa.Mqtt.Stimuli;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using NSubstitute;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Elsa.Mqtt.UnitTests.Services;

public class MqttSubscriberManagerTests
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<Elsa.Mqtt.Activities.MqttMessageReceived>();

    [Fact]
    public async Task BindBookmarksAsync_CreatesClientOnce_WhenCalledConcurrentlyForSameConnection()
    {
        const int callerCount = 16;
        var factory = new GatedMqttClientFactory(Substitute.For<IMqttClient>());
        var manager = new MqttSubscriberManager(
            MsOptions.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory);

        var callers = Enumerable.Range(0, callerCount)
            .Select(i => Task.Run(() => manager.BindBookmarksAsync([MakeBookmark($"b{i}", "Default")])))
            .ToList();

        await factory.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        factory.Gate.SetResult();
        await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, factory.CallCount);
    }

    [Fact]
    public async Task DisposeAsync_CancelsRecovery_AfterTenantStopKeepsSharedClient()
    {
        var reconnectStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<MqttClientDisconnectedEventArgs, Task>? disconnected = null;
        var mqttClient = Substitute.For<IMqttClient>();
        mqttClient.When(c => c.DisconnectedAsync += Arg.Any<Func<MqttClientDisconnectedEventArgs, Task>>())
            .Do(call => disconnected = call.Arg<Func<MqttClientDisconnectedEventArgs, Task>>());
        mqttClient.SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns((MqttClientSubscribeResult)null!);
        mqttClient.UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns((MqttClientUnsubscribeResult)null!);

        var factory = new RecoveryMqttClientFactory(mqttClient, reconnectStarted, reconnectCancelled);

        var manager = new MqttSubscriberManager(
            MsOptions.Create(new MqttOptions { ReconnectBaseDelay = TimeSpan.FromMilliseconds(10) }),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory);

        await manager.BindBookmarksAsync([MakeBookmark("b1", "Default")]);
        Assert.Equal(1, factory.CallCount);

        await manager.StopCurrentTenantBindingsAsync();
        Assert.Single(Subscribers(manager));
        Assert.Equal(1, factory.CallCount);

        Assert.NotNull(disconnected);
        _ = disconnected!(new MqttClientDisconnectedEventArgs(
            true, null, MqttClientDisconnectReason.UnspecifiedError, null, null, null));
        var token = await reconnectStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await manager.DisposeAsync();
        await reconnectCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(token.IsCancellationRequested);
        Assert.Empty(Subscribers(manager));
    }

    private static ConcurrentDictionary<string, MqttSubscriber> Subscribers(IMqttSubscriberManager manager)
    {
        var field = typeof(MqttSubscriberManager).GetField("_subscribers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (ConcurrentDictionary<string, MqttSubscriber>)field.GetValue(manager)!;
    }

    private static StoredBookmark MakeBookmark(string id, string connectionName) => new()
    {
        Id = id,
        Name = ActivityTypeName,
        WorkflowInstanceId = "wf-" + id,
        Payload = new MqttMessageReceivedStimulus { ConnectionName = connectionName, Topics = ["sensors/temp"] }
    };

    private sealed class RecoveryMqttClientFactory(
        IMqttClient client,
        TaskCompletionSource<CancellationToken> reconnectStarted,
        TaskCompletionSource reconnectCancelled) : IMqttClientFactory
    {
        public int CallCount { get; private set; }

        public async Task<IMqttClient> CreateClientAsync(string? connectionName = null, CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (CallCount == 1)
                return client;

            reconnectStarted.TrySetResult(cancellationToken);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                reconnectCancelled.TrySetResult();
                throw;
            }

            return client;
        }
    }

    private sealed class GatedMqttClientFactory(IMqttClient client) : IMqttClientFactory
    {
        private int _callCount;

        public int CallCount => _callCount;
        public TaskCompletionSource FirstCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IMqttClient> CreateClientAsync(string? connectionName = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            FirstCallStarted.TrySetResult();
            await Gate.Task;
            return client;
        }
    }
}
