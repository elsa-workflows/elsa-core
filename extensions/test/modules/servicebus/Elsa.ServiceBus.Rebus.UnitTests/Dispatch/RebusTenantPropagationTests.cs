using System.Collections.Concurrent;
using Elsa.Common.Multitenancy;
using Elsa.Common.Serialization;
using Elsa.ServiceBus.Rebus;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.Messages;
using Elsa.ServiceBus.Rebus.Pipeline;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using Elsa.ServiceBus.Rebus.UnitTests.Broadcast;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Results;
using Elsa.Workflows.Serialization.Serializers;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Rebus.Handlers;
using Rebus.Messages;
using Rebus.Pipeline;
using Rebus.Pipeline.Send;
using Rebus.Transport;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.UnitTests.Dispatch;

/// <summary>
/// Real in-memory Rebus work and broadcast buses restore the sending tenant on consume.
/// </summary>
public class RebusTenantPropagationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task StimulusDispatch_TwoTenants_RestoresTheSendingTenantOnConsume()
    {
        var seen = new List<string>();
        var delivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var accessor = new DefaultTenantAccessor();
        var sender = Substitute.For<IStimulusSender>();
        sender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                if (seen.Count >= 2)
                    delivered.TrySetResult(seen.Count);
                return Task.FromResult(new SendStimulusResult([]));
            });

        await using var instance = await StartWorkBusAsync(accessor, services =>
        {
            services.AddSingleton(sender);
            new RebusStimulusDispatcherFeature().ConfigureServices(services);
        });
        await using var scope = instance.Provider.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IStimulusDispatcher>();

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await dispatcher.SendAsync(new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = "from-a" });

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await dispatcher.SendAsync(new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = "from-b" });

        await delivered.Task.WaitAsync(Timeout);

        Assert.Equal(["tenant-a", "tenant-b"], seen);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task PendingInstanceDispatch_RestoresTheSendingTenantOnConsume()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = Substitute.For<IWorkflowRuntime>();
        runtime.CreateClientAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            seen.TrySetResult(accessor.TenantId);
            var client = Substitute.For<IWorkflowClient>();
            client.RunInstanceIfPendingAsync(Arg.Any<RunWorkflowInstanceRequest>(), Arg.Any<CancellationToken>())
                .Returns(new RunWorkflowInstanceResponse());
            return new ValueTask<IWorkflowClient>(client);
        });

        await using var instance = await StartWorkBusAsync(accessor, services =>
        {
            services.AddSingleton(runtime);
            new RebusWorkflowDispatcherFeature().ConfigureServices(services);
        });

        var bus = instance.Provider.GetRequiredService<global::Rebus.Bus.IBus>();
        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await bus.SendLocal(new DispatchPendingWorkflowInstanceMessage("instance-a", "start", "delivery-1"));

        var ambient = await seen.Task.WaitAsync(Timeout);
        Assert.Equal("tenant-a", ambient);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task IncomingStep_UnknownTenant_ThrowsAndDoesNotCallNext()
    {
        var finder = Substitute.For<ITenantFinder>();
        finder.FindByIdAsync("missing", Arg.Any<CancellationToken>()).Returns((Tenant?)null);
        var services = new ServiceCollection().AddSingleton<ITenantFinder>(finder).BuildServiceProvider();
        var step = new TenantIncomingStep(services);
        var nextCalled = false;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            step.Process(IncomingContext("missing"), () =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            }));

        Assert.False(nextCalled);
    }

    [Fact]
    public async Task IncomingStep_NamedTenantWithoutFinder_DoesNotSetAmbientTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var services = new ServiceCollection().AddSingleton<ITenantAccessor>(accessor).BuildServiceProvider();
        var step = new TenantIncomingStep(services);
        var nextCalled = false;
        string? ambientDuringNext = "unset";

        await step.Process(IncomingContext("missing"), () =>
        {
            nextCalled = true;
            ambientDuringNext = accessor.TenantId;
            return Task.CompletedTask;
        });

        Assert.True(nextCalled);
        Assert.Equal(Tenant.DefaultTenantId, ambientDuringNext);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task DefaultTenant_DoesNotSetTenantHeader()
    {
        var accessor = new DefaultTenantAccessor();
        var seenHeaders = new TaskCompletionSource<IDictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var instance = await StartWorkBusAsync(accessor, services =>
        {
            services.AddTransient<IHandleMessages<DispatchStimulusMessage>, HeaderProbeHandler>();
            services.AddSingleton(seenHeaders);
            services.AddSingleton(Substitute.For<IStimulusSender>());
            services.AddSingleton<IPayloadSerializer>(_ => new JsonPayloadSerializer(
                new ServiceCollection().AddLogging().AddSingleton(SerializationTypeRegistry.CreateDefault()).BuildServiceProvider()));
        });

        var payload = instance.Provider.GetRequiredService<IPayloadSerializer>();
        var bus = instance.Provider.GetRequiredService<global::Rebus.Bus.IBus>();
        await bus.SendLocal(new DispatchStimulusMessage(payload.Serialize(new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = "x" })));

        var headers = await seenHeaders.Task.WaitAsync(Timeout);
        Assert.False(headers.ContainsKey(HeaderNames.TenantId));
    }

    [Fact]
    public async Task Broadcast_RestoresTheSendingTenantOnConsume()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var instance = await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: services =>
        {
            RegisterTenancy(services, accessor, CreateFinder());
            services.AddSingleton(seen);
            services.AddSingleton(accessor);
            services.AddRebusBroadcastHandler<Ping, PingTenantHandler>();
        });

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await instance.Broadcast.PublishAsync(new Ping("hello"));

        var ambient = await seen.Task.WaitAsync(Timeout);
        Assert.Equal("tenant-b", ambient);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task OutgoingStep_NamedTenant_SetsHeader_DefaultTenant_DoesNot()
    {
        var accessor = new DefaultTenantAccessor();
        var step = new TenantOutgoingStep(accessor);

        var named = OutgoingContext();
        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await step.Process(named.Context, () => Task.CompletedTask);
        Assert.Equal("tenant-a", named.Message.Headers[HeaderNames.TenantId]);

        var unnamed = OutgoingContext();
        await step.Process(unnamed.Context, () => Task.CompletedTask);
        Assert.False(unnamed.Message.Headers.ContainsKey(HeaderNames.TenantId));
    }

    [Fact]
    public async Task AgnosticTenant_DoesNotSetTenantHeader()
    {
        var accessor = new DefaultTenantAccessor();
        var seenHeaders = new TaskCompletionSource<IDictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var instance = await StartWorkBusAsync(accessor, services =>
        {
            services.AddTransient<IHandleMessages<DispatchStimulusMessage>, HeaderProbeHandler>();
            services.AddSingleton(seenHeaders);
            services.AddSingleton(Substitute.For<IStimulusSender>());
            services.AddSingleton<IPayloadSerializer>(_ => new JsonPayloadSerializer(
                new ServiceCollection().AddLogging().AddSingleton(SerializationTypeRegistry.CreateDefault()).BuildServiceProvider()));
        });

        var payload = instance.Provider.GetRequiredService<IPayloadSerializer>();
        var bus = instance.Provider.GetRequiredService<global::Rebus.Bus.IBus>();
        using (accessor.PushContext(new Tenant { Id = Tenant.AgnosticTenantId, Name = Tenant.AgnosticTenantId }))
            await bus.SendLocal(new DispatchStimulusMessage(payload.Serialize(new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = "x" })));

        var headers = await seenHeaders.Task.WaitAsync(Timeout);
        Assert.False(headers.ContainsKey(HeaderNames.TenantId));
    }

    [Fact]
    public async Task AgnosticTenantHeader_ContinuesWithoutRestore()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = Substitute.For<IStimulusSender>();
        sender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.TrySetResult(accessor.TenantId);
                return Task.FromResult(new SendStimulusResult([]));
            });

        await using var instance = await StartWorkBusAsync(accessor, services =>
        {
            services.AddSingleton(sender);
            new RebusStimulusDispatcherFeature().ConfigureServices(services);
        });

        var bus = instance.Provider.GetRequiredService<global::Rebus.Bus.IBus>();
        var payload = instance.Provider.GetRequiredService<IPayloadSerializer>();
        var request = payload.Serialize(new DispatchStimulusRequest { ActivityTypeName = "Elsa.Event", Stimulus = "x" });
        await bus.SendLocal(new DispatchStimulusMessage(request), new Dictionary<string, string>
        {
            [HeaderNames.TenantId] = Tenant.AgnosticTenantId
        });

        var ambient = await seen.Task.WaitAsync(Timeout);
        Assert.Equal(Tenant.DefaultTenantId, ambient);
        Assert.Null(accessor.Tenant);
    }

    private static async Task<BroadcastInstance> StartWorkBusAsync(
        DefaultTenantAccessor accessor,
        Action<IServiceCollection> configure,
        ITenantFinder? finder = null)
    {
        finder ??= CreateFinder();
        var payloadServices = new ServiceCollection().AddLogging().AddSingleton(SerializationTypeRegistry.CreateDefault()).BuildServiceProvider();
        var payloadSerializer = new JsonPayloadSerializer(payloadServices);

        return await BroadcastInstance.StartAsync(new InMemNetwork(), configureServices: services =>
        {
            RegisterTenancy(services, accessor, finder);
            services.AddSingleton<IPayloadSerializer>(payloadSerializer);
            configure(services);
        });
    }

    private static void RegisterTenancy(IServiceCollection services, DefaultTenantAccessor accessor, ITenantFinder finder)
    {
        services.AddSingleton<ITenantAccessor>(accessor);
        services.AddSingleton(finder);
        services.AddSingleton<ITenantScopeFactory, DefaultTenantScopeFactory>();
    }

    private static IncomingStepContext IncomingContext(string tenantId)
    {
        var headers = new Dictionary<string, string> { [HeaderNames.TenantId] = tenantId };
        var transaction = Substitute.For<ITransactionContext>();
        transaction.Items.Returns(new ConcurrentDictionary<string, object>());
        return new IncomingStepContext(new TransportMessage(headers, []), transaction);
    }

    private static (OutgoingStepContext Context, Message Message) OutgoingContext()
    {
        var message = new Message(new Dictionary<string, string>(), new object());
        var transaction = Substitute.For<ITransactionContext>();
        transaction.Items.Returns(new ConcurrentDictionary<string, object>());
        var context = new OutgoingStepContext(message, transaction, new DestinationAddresses([]));
        return (context, message);
    }

    private static ITenantFinder CreateFinder()
    {
        var finder = Substitute.For<ITenantFinder>();
        finder.FindByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var id = call.Arg<string>();
            return id is "tenant-a" or "tenant-b"
                ? new Tenant { Id = id, Name = id }
                : null;
        });
        return finder;
    }

    public sealed record Ping(string Text);

    private sealed class PingTenantHandler(ITenantAccessor accessor, TaskCompletionSource<string> seen) : IHandleMessages<Ping>
    {
        public Task Handle(Ping message)
        {
            seen.TrySetResult(accessor.TenantId);
            return Task.CompletedTask;
        }
    }

    private sealed class HeaderProbeHandler(TaskCompletionSource<IDictionary<string, string>> seen) : IHandleMessages<DispatchStimulusMessage>
    {
        public Task Handle(DispatchStimulusMessage message)
        {
            var headers = global::Rebus.Pipeline.MessageContext.Current?.Headers ?? new Dictionary<string, string>();
            seen.TrySetResult(new Dictionary<string, string>(headers));
            return Task.CompletedTask;
        }
    }
}
