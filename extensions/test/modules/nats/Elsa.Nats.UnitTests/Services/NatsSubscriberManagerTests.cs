using Elsa.Nats.Contracts;
using Elsa.Nats.Services;
using Elsa.Nats.Stimuli;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NATS.Client.Core;
using NSubstitute;

namespace Elsa.Nats.UnitTests.Services;

public class NatsSubscriberManagerTests
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<Elsa.Nats.Activities.NatsMessageReceived>();

    [Fact]
    public async Task BindBookmarksAsync_CreatesConnectionOnce_WhenCalledConcurrentlyForSameConnection()
    {
        const int callerCount = 16;
        var factory = new GatedNatsConnectionFactory(FakeNatsConnection.Create());
        var manager = new NatsSubscriberManager(
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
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

    private static StoredBookmark MakeBookmark(string id, string connectionName) => new()
    {
        Id = id,
        Name = ActivityTypeName,
        WorkflowInstanceId = "wf-" + id,
        Payload = new NatsMessageReceivedStimulus { ConnectionName = connectionName, Subjects = ["orders.new"] }
    };

    private sealed class GatedNatsConnectionFactory(INatsConnection connection) : INatsConnectionFactory
    {
        private int _callCount;

        public int CallCount => _callCount;
        public TaskCompletionSource FirstCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<INatsConnection> CreateConnectionAsync(string? connectionName = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            FirstCallStarted.TrySetResult();
            await Gate.Task;
            return connection;
        }
    }
}
