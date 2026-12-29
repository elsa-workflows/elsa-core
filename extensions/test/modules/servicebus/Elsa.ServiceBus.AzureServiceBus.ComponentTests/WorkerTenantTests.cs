using Azure.Messaging.ServiceBus;
using Elsa.Common.Multitenancy;
using Elsa.ServiceBus.AzureServiceBus.Activities;
using Elsa.ServiceBus.AzureServiceBus.Contracts;
using Elsa.ServiceBus.AzureServiceBus.Handlers;
using Elsa.ServiceBus.AzureServiceBus.Models;
using Elsa.ServiceBus.AzureServiceBus.Services;
using Elsa.ServiceBus.AzureServiceBus.Tasks;
using Elsa.Tenants.Options;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Results;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Elsa.ServiceBus.AzureServiceBus.ComponentTests;

public class WorkerTenantTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task TwoTenants_CannotShareTheSameQueue()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.StartWorkerAsync("orders", null);

        var error = await Assert.ThrowsAsync<WorkerTenantConflictException>(async () =>
        {
            using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
                await manager.StartWorkerAsync("orders", null);
        });

        Assert.DoesNotContain("tenant-a", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant-b", error.Message, StringComparison.Ordinal);
        Assert.Equal("tenant-a", error.OwnerTenantId);
        Assert.Equal("tenant-b", error.IncomingTenantId);
        Assert.Single(manager.Workers);
        Assert.Equal("tenant-a", manager.Workers.Single().TenantId);
    }

    [Fact]
    public async Task SameTenant_Rebind_ReusesTheWorker()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await manager.StartWorkerAsync("orders", null);
            await manager.StartWorkerAsync("orders", null);
        }

        Assert.Single(manager.Workers);
    }

    [Fact]
    public async Task DistinctQueues_KeepSeparateWorkers()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.StartWorkerAsync("queue-a", null);
        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.StartWorkerAsync("queue-b", null);

        Assert.Equal(2, manager.Workers.Count());
    }

    [Fact]
    public async Task DefaultAndNamed_CannotShareTheSameQueue()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        await manager.StartWorkerAsync("orders", null);

        var error = await Assert.ThrowsAsync<WorkerTenantConflictException>(async () =>
        {
            using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await manager.StartWorkerAsync("orders", null);
        });

        Assert.DoesNotContain("tenant-a", error.Message, StringComparison.Ordinal);
        Assert.Single(manager.Workers);
    }

    [Fact]
    public async Task DefaultTenant_AllowsReuseWithoutRefusal()
    {
        using var services = CreateServices(_ => new ImmediateProcessor(), tenantAccessor: null);
        var manager = new WorkerManager(services);

        await manager.StartWorkerAsync("orders", null);
        await manager.StartWorkerAsync("orders", null);

        Assert.Single(manager.Workers);
    }

    [Fact]
    public async Task InvokeWorkflows_RestoresTheWorkerTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var sender = Substitute.For<IStimulusSender>();
        sender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                return Task.FromResult(new SendStimulusResult([]));
            });

        using var services = CreateServices(_ => new ImmediateProcessor(), accessor, sender);
        Worker worker;
        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            var manager = new WorkerManager(services);
            await manager.StartWorkerAsync("orders", null);
            worker = manager.Workers.Single();
        }

        Assert.Null(accessor.Tenant);
        var message = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("payload"), messageId: "1");
        await worker.InvokeWorkflowsAsync(message, CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task DefaultWorker_RunsAsDefaultWhenNamedTenantOpenedConnection()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var sender = Substitute.For<IStimulusSender>();
        sender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                return Task.FromResult(new SendStimulusResult([]));
            });

        using var services = CreateServices(_ => new ImmediateProcessor(), accessor, sender);
        Worker worker;
        using (accessor.PushContext(Tenant.Default))
        {
            var manager = new WorkerManager(services);
            await manager.StartWorkerAsync("orders", null);
            worker = manager.Workers.Single();
        }

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await worker.InvokeWorkflowsAsync(
                ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("payload"), messageId: "1"),
                CancellationToken.None);
            Assert.Equal([Tenant.DefaultTenantId], seen);
            Assert.Equal("tenant-a", accessor.TenantId);
        }
    }

    [Fact]
    public async Task StartWorkers_AgnosticTrigger_SeenBySecondTenant_DoesNotThrow()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);
        var start = new StartWorkers(TriggerStore(AsbTrigger(Tenant.AgnosticTenantId)), EmptyBookmarks(), manager);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await start.StartAsync(CancellationToken.None);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await start.StartAsync(CancellationToken.None);

        Assert.Single(manager.Workers);
        Assert.Equal("tenant-a", manager.Workers.Single().TenantId);
    }

    [Fact]
    public async Task StartWorkers_SecondTenantOwnTrigger_SkipsConflict()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await new StartWorkers(TriggerStore(AsbTrigger("tenant-a")), EmptyBookmarks(), manager).StartAsync(CancellationToken.None);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await new StartWorkers(TriggerStore(AsbTrigger("tenant-b")), EmptyBookmarks(), manager).StartAsync(CancellationToken.None);

        Assert.Single(manager.Workers);
        Assert.Equal("tenant-a", manager.Workers.Single().TenantId);
    }

    [Fact]
    public async Task WorkerManager_ResolvedFromFeatureRegistration_CapturesNamedTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        await using var services = CreateServices(_ => new ImmediateProcessor(), accessor, registerWorkerManager: true);
        var manager = services.GetRequiredService<IWorkerManager>();

        using (accessor.PushContext(tenant))
            await manager.StartWorkerAsync("orders", null);

        Assert.Same(tenant, manager.Workers.Single().Tenant);
    }

    [Fact]
    public async Task InvokeWorkflows_UsesTheCapturedTenantInstance()
    {
        var accessor = new DefaultTenantAccessor();
        Tenant? seenTenant = null;
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        var sender = Substitute.For<IStimulusSender>();
        sender.SendAsync(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<StimulusMetadata?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seenTenant = accessor.Tenant;
                return Task.FromResult(new SendStimulusResult([]));
            });

        using var services = CreateServices(_ => new ImmediateProcessor(), accessor, sender);
        Worker worker;
        using (accessor.PushContext(tenant))
        {
            var manager = new WorkerManager(services);
            await manager.StartWorkerAsync("orders", null);
            worker = manager.Workers.Single();
        }

        await worker.InvokeWorkflowsAsync(
            ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("payload"), messageId: "1"),
            CancellationToken.None);

        Assert.Same(tenant, seenTenant);
    }

    [Fact]
    public async Task UpdateWorkers_SecondTenantTrigger_SkipsConflict()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);
        var handler = new UpdateWorkers(manager);
        var workflow = new Workflow { Identity = new WorkflowIdentity("def", 1, "v1", "def"), Root = new WriteLine("x") { Id = "root" } };

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await handler.HandleAsync(new WorkflowTriggersIndexed(new IndexedWorkflowTriggers(workflow, [AsbTrigger("tenant-a")], [], [])), CancellationToken.None);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await handler.HandleAsync(new WorkflowTriggersIndexed(new IndexedWorkflowTriggers(workflow, [AsbTrigger("tenant-b")], [], [])), CancellationToken.None);

        Assert.Single(manager.Workers);
        Assert.Equal("tenant-a", manager.Workers.Single().TenantId);
    }

    [Fact]
    public async Task StartWorkers_SecondTenantBookmark_SkipsConflict()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await new StartWorkers(EmptyTriggers(), BookmarkStore(AsbBookmark()), manager).StartAsync(CancellationToken.None);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await new StartWorkers(EmptyTriggers(), BookmarkStore(AsbBookmark()), manager).StartAsync(CancellationToken.None);

        Assert.Single(manager.Workers);
        Assert.Equal("tenant-a", manager.Workers.Single().TenantId);
    }

    [Fact]
    public async Task UpdateWorkers_BookmarkConflict_Skips()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);
        var handler = new UpdateWorkers(manager);
        var bookmark = new Bookmark
        {
            Name = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>(),
            Payload = new MessageReceivedStimulus { QueueOrTopic = "orders" }
        };

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await handler.HandleAsync(new WorkflowBookmarksIndexed(new IndexedWorkflowBookmarks(null!, [bookmark], [], [])), CancellationToken.None);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await handler.HandleAsync(new WorkflowBookmarksIndexed(new IndexedWorkflowBookmarks(null!, [bookmark], [], [])), CancellationToken.None);

        Assert.Single(manager.Workers);
        Assert.Equal("tenant-a", manager.Workers.Single().TenantId);
    }

    [Fact]
    public async Task EmptySubscription_ReusesTheExistingWorker()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateServices(_ => new ImmediateProcessor(), accessor);
        var manager = new WorkerManager(services);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await manager.StartWorkerAsync("orders", null);
            await manager.StartWorkerAsync("orders", "");
        }

        Assert.Single(manager.Workers);
    }

    private static StoredTrigger AsbTrigger(string? tenantId) => new()
    {
        Id = "t1",
        Name = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>(),
        TenantId = tenantId,
        Payload = new MessageReceivedStimulus { QueueOrTopic = "orders" }
    };

    private static ITriggerStore TriggerStore(StoredTrigger trigger)
    {
        var store = Substitute.For<ITriggerStore>();
        store.FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<IEnumerable<StoredTrigger>>([trigger]));
        return store;
    }

    private static IBookmarkStore EmptyBookmarks()
    {
        var store = Substitute.For<IBookmarkStore>();
        store.FindManyAsync(Arg.Any<BookmarkFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<IEnumerable<StoredBookmark>>([]));
        return store;
    }

    private static ITriggerStore EmptyTriggers()
    {
        var store = Substitute.For<ITriggerStore>();
        store.FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<IEnumerable<StoredTrigger>>([]));
        return store;
    }

    private static StoredBookmark AsbBookmark() => new()
    {
        Id = "bm1",
        Name = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>(),
        WorkflowInstanceId = "wf1",
        Payload = new MessageReceivedStimulus { QueueOrTopic = "orders" }
    };

    private static IBookmarkStore BookmarkStore(StoredBookmark bookmark)
    {
        var store = Substitute.For<IBookmarkStore>();
        store.FindManyAsync(Arg.Any<BookmarkFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<IEnumerable<StoredBookmark>>([bookmark]));
        return store;
    }

    private static ServiceProvider CreateServices(
        Func<string, ImmediateProcessor> createProcessor,
        ITenantAccessor? tenantAccessor,
        IStimulusSender? stimulusSender = null,
        bool registerWorkerManager = false)
    {
        var client = Substitute.For<ServiceBusClient>();
        client.CreateProcessor(Arg.Any<string>(), Arg.Any<ServiceBusProcessorOptions>())
            .Returns(call => createProcessor(call.Arg<string>()));

        var services = new ServiceCollection().AddLogging().AddSingleton(client)
            .Configure<TenantsOptions>(options => options.IsEnabled = true);
        if (tenantAccessor != null)
            services.AddSingleton(tenantAccessor);
        if (stimulusSender != null)
            services.AddSingleton(stimulusSender);
        else
            services.AddSingleton(Substitute.For<IStimulusSender>());
        if (registerWorkerManager)
            services.AddSingleton<IWorkerManager, WorkerManager>();
        return services.BuildServiceProvider();
    }

    private sealed class ImmediateProcessor : ServiceBusProcessor
    {
        public override Task StartProcessingAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
