using System.Net;
using System.Net.Sockets;
using Elsa.Common.Multitenancy;
using Elsa.Features.Implementations;
using Elsa.Mediator.Contracts;
using Elsa.Mqtt.Features;
using Elsa.Mqtt.Handlers;
using Elsa.Mqtt.Models;
using Elsa.Mqtt.Notifications;
using Elsa.Mqtt.Options;
using Elsa.Mqtt.Contracts;
using Elsa.Mqtt.Services;
using Elsa.Mqtt.Stimuli;
using Elsa.Mqtt.Tasks;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using MQTTnet.Server;
using NSubstitute;

namespace Elsa.Mqtt.UnitTests.Handlers;

public class TriggerMqttWorkflowsTenantTests
{
    [Fact]
    public async Task DistinctTopics_RestoreTheBindingTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["tenant-a/orders"] = "tenant-a";
        options.TopicTenantMappings["tenant-b/orders"] = "tenant-b";
        var (handler, subscriber) = CreateHandler(accessor, seen, options, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["tenant-a/orders"]));
        await subscriber.BindTriggerAsync(Binding("tenant-b", ["tenant-b/orders"]));

        await handler.HandleAsync(Notification(subscriber, "tenant-b/orders"), CancellationToken.None);

        Assert.Equal(["tenant-b"], seen);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task OverlappingTopics_WithoutMapping_DoNotDeliverAndLogAWarning()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var logger = new ListLogger();
        var (handler, subscriber) = CreateHandler(accessor, seen, logger: logger, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["sensors/temp"]));
        await subscriber.BindTriggerAsync(Binding("tenant-b", ["sensors/temp"]));

        await handler.HandleAsync(Notification(subscriber, "sensors/temp"), CancellationToken.None);

        Assert.Empty(seen);
        Assert.Contains(logger.Messages, message => message.Contains("sensors/temp", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OverlappingTopics_WithMapping_DeliverOnlyToMappedTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["sensors/temp"] = "tenant-a";
        var (handler, subscriber) = CreateHandler(accessor, seen, options, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["sensors/temp"]));
        await subscriber.BindTriggerAsync(Binding("tenant-b", ["sensors/temp"]));

        await handler.HandleAsync(Notification(subscriber, "sensors/temp"), CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
    }

    [Fact]
    public async Task Bookmark_RestoresTheBindingTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var queue = Substitute.For<IBookmarkQueue>();
        queue.EnqueueAsync(Arg.Any<NewBookmarkQueueItem>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                return Task.CompletedTask;
            });

        var subscriber = CreateSubscriber();
        await subscriber.BindBookmarkAsync(new MqttBookmarkBinding("instance-b", null, "bm-b",
            new MqttMessageReceivedStimulus { ConnectionName = "Default", Topics = ["tenant-b/orders"] })
        {
            Tenant = new Tenant { Id = "tenant-b", Name = "tenant-b" }
        });

        var mapped = new MqttOptions();
        mapped.TopicTenantMappings["tenant-b/orders"] = "tenant-b";
        var handler = new TriggerMqttWorkflows(
            Substitute.For<ITriggerInvoker>(),
            queue,
            accessor,
            Microsoft.Extensions.Options.Options.Create(mapped),
            NullLogger<TriggerMqttWorkflows>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        await handler.HandleAsync(Notification(subscriber, "tenant-b/orders"), CancellationToken.None);

        Assert.Equal(["tenant-b"], seen);
    }

    [Fact]
    public async Task DefaultTenantBinding_RunsAsDefaultWhenNamedTenantOpenedConnection()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions { AllowUnmappedSoleListener = true };
        var (handler, subscriber) = CreateHandler(accessor, seen, options, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding(Tenant.DefaultTenantId, ["orders"]));

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);
            Assert.Equal([Tenant.DefaultTenantId], seen);
            Assert.Equal("tenant-a", accessor.TenantId);
        }
    }

    [Fact]
    public async Task Restore_UsesTheCapturedTenantInstance()
    {
        var accessor = new DefaultTenantAccessor();
        Tenant? seenTenant = null;
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        var invoker = Substitute.For<ITriggerInvoker>();
        invoker.InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seenTenant = accessor.Tenant;
                return Task.FromResult(new StartWorkflowResponse
                {
                    WorkflowInstanceId = "i",
                    Status = WorkflowStatus.Finished,
                    SubStatus = WorkflowSubStatus.Finished
                });
            });

        var mapped = new MqttOptions();
        mapped.TopicTenantMappings["orders"] = "tenant-a";
        var handler = new TriggerMqttWorkflows(
            invoker,
            Substitute.For<IBookmarkQueue>(),
            accessor,
            Microsoft.Extensions.Options.Options.Create(mapped),
            NullLogger<TriggerMqttWorkflows>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        var subscriber = CreateSubscriber();
        await subscriber.BindTriggerAsync(new MqttTriggerBinding(
            new Workflow
            {
                Identity = new WorkflowIdentity("tenant-a", 1, "v-a", "tenant-a"),
                Root = new WriteLine("x") { Id = "root" }
            },
            "t-a",
            "root",
            new MqttMessageReceivedStimulus { ConnectionName = "Default", Topics = ["orders"] })
        {
            Tenant = tenant
        });

        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Same(tenant, seenTenant);
    }

    [Fact]
    public async Task SharedTrigger_WithMappedOwner_RunsAsMappedTenantNotStar()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["orders"] = "tenant-a";
        var (handler, subscriber) = CreateHandler(accessor, seen, options, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding(Tenant.AgnosticTenantId, ["orders"]));

        Assert.Equal(Tenant.AgnosticTenantId, subscriber.TriggerBindings.Values.Single().TenantId);
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);
        Assert.Equal(["tenant-a"], seen);
        Assert.DoesNotContain(Tenant.AgnosticTenantId, seen);
    }

    [Fact]
    public async Task SharedTrigger_UsesResolvedTenantInstance()
    {
        var accessor = new DefaultTenantAccessor();
        var real = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        Tenant? seenTenant = null;
        var invoker = Substitute.For<ITriggerInvoker>();
        invoker.InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seenTenant = accessor.Tenant;
                return Task.FromResult(new StartWorkflowResponse
                {
                    WorkflowInstanceId = "i",
                    Status = WorkflowStatus.Finished,
                    SubStatus = WorkflowSubStatus.Finished
                });
            });

        var options = new MqttOptions();
        options.TopicTenantMappings["orders"] = "tenant-a";
        var handler = new TriggerMqttWorkflows(
            invoker,
            Substitute.For<IBookmarkQueue>(),
            accessor,
            Microsoft.Extensions.Options.Options.Create(options),
            NullLogger<TriggerMqttWorkflows>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }),
            CreateTenantService(real));

        var subscriber = CreateSubscriber();
        await subscriber.BindTriggerAsync(Binding(Tenant.AgnosticTenantId, ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Same(real, seenTenant);
    }

    [Fact]
    public async Task SharedTrigger_UnknownMappedOwner_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["orders"] = "ghost";
        var (handler, subscriber) = CreateHandler(accessor, seen, options, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding(Tenant.AgnosticTenantId, ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task SharedTrigger_InactiveMappedOwner_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["orders"] = "tenant-inactive";
        var (handler, subscriber) = CreateHandler(
            accessor,
            seen,
            options,
            tenancyEnabled: true,
            tenantService: CreateTenantService(new Tenant { Id = "tenant-a", Name = "tenant-a" }));

        await subscriber.BindTriggerAsync(Binding(Tenant.AgnosticTenantId, ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task SharedTrigger_OverrideWithoutMessagingTrigger_IsSkipped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["orders"] = "tenant-a";
        var (handler, subscriber) = CreateHandler(
            accessor,
            seen,
            options,
            tenancyEnabled: true,
            triggerStore: HideSharedFor("tenant-a", "t-*", accessor));

        await subscriber.BindTriggerAsync(Binding(Tenant.AgnosticTenantId, ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task NamedTrigger_DoesNotResolveDeliveryTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions();
        options.TopicTenantMappings["orders"] = "tenant-a";
        var tenantService = Substitute.For<ITenantService>();
        var (handler, subscriber) = CreateHandler(
            accessor,
            seen,
            options,
            tenancyEnabled: true,
            tenantService: tenantService);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
        await tenantService.DidNotReceive().FindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LiveBroker_DistinctTopics_DeliverToTheMatchingTenant()
    {
        var port = FreePort();
        await using var broker = await InProcessMqttServer.StartAsync(port);

        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var delivered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var invoker = Substitute.For<ITriggerInvoker>();
        invoker.InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                delivered.TrySetResult(seen.Count);
                return Task.FromResult(new StartWorkflowResponse
                {
                    WorkflowInstanceId = "i",
                    Status = WorkflowStatus.Finished,
                    SubStatus = WorkflowSubStatus.Finished
                });
            });

        var liveOptions = new MqttOptions();
        liveOptions.TopicTenantMappings["tenant-a/orders"] = "tenant-a";
        liveOptions.TopicTenantMappings["tenant-b/orders"] = "tenant-b";
        var handler = new TriggerMqttWorkflows(
            invoker,
            Substitute.For<IBookmarkQueue>(),
            accessor,
            Microsoft.Extensions.Options.Options.Create(liveOptions),
            NullLogger<TriggerMqttWorkflows>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        var mediator = Substitute.For<IMediator>();
        mediator.SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(call => handler.HandleAsync((MqttMessageReceivedNotification)call.Arg<INotification>(), call.Arg<CancellationToken>()));

        var scope = Substitute.For<IServiceScope>();
        scope.ServiceProvider.GetService(typeof(IMediator)).Returns(mediator);
        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        scopeFactory.CreateAsyncScope().Returns(new AsyncServiceScope(scope));
        scopeFactory.CreateScope().Returns(scope);

        var factory = new MQTTnet.MqttClientFactory();
        var mqttClient = factory.CreateMqttClient();
        await mqttClient.ConnectAsync(new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port)
            .WithClientId($"elsa-{Guid.NewGuid():N}")
            .Build());

        using var subscriber = new MqttSubscriber(
            "Default",
            mqttClient,
            scopeFactory,
            Substitute.For<ILogger<MqttSubscriber>>(),
            maxReconnectAttempts: 1,
            reconnectBaseDelay: TimeSpan.FromMilliseconds(1));

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["tenant-a/orders"]));
        await subscriber.BindTriggerAsync(Binding("tenant-b", ["tenant-b/orders"]));

        await PublishMqttAsync(port, "tenant-b/orders", "b-payload");
        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(["tenant-b"], seen);
    }

    [Fact]
    public async Task StopCurrentTenant_RemovesOnlyThatTenantBindings()
    {
        var factory = new CountingMqttClientFactory();
        var accessor = new DefaultTenantAccessor();
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Bookmark("bm-a", "tenant-a", ["a/topic"])]);
        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Bookmark("bm-b", "tenant-b", ["b/topic"])]);
        Assert.Equal(1, factory.Created);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            var task = new StartMqttSubscriptionsTask(manager);
            await task.StopAsync(CancellationToken.None);
        }

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Bookmark("bm-b2", "tenant-b", ["b/topic-2"])]);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task Manager_ResolvedFromFeatureRegistration_BindsNamedTenantBookmark()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new CountingMqttClientFactory();
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(accessor)
            .AddSingleton<IMqttClientFactory>(factory)
            .Configure<MqttOptions>(_ => { })
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddSingleton<IMqttSubscriberManager, MqttSubscriberManager>()
            .BuildServiceProvider();

        var manager = services.GetRequiredService<IMqttSubscriberManager>();
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };

        using (accessor.PushContext(tenant))
            await manager.BindBookmarksAsync([Bookmark("bm-a", "tenant-a", ["a/topic"])]);

        var binding = BookmarkBinding(manager, "bm-a");
        Assert.Equal("tenant-a", binding.TenantId);
        Assert.Same(tenant, binding.Tenant);

        using (accessor.PushContext(tenant))
            await new StartMqttSubscriptionsTask(manager).StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task BindBookmarks_UsesStoredTenantId_WhenAmbientDiffers()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new CountingMqttClientFactory();
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Bookmark("bm-a", "tenant-a", ["a/topic"])]);

        Assert.Equal("tenant-a", BookmarkBinding(manager, "bm-a").TenantId);
    }

    [Fact]
    public async Task BindBookmarks_AgnosticStoredId_KeepsSharedBinding()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new CountingMqttClientFactory();
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(tenant))
            await manager.BindBookmarksAsync([Bookmark("bm-star", Tenant.AgnosticTenantId, ["a/topic"])]);

        var binding = BookmarkBinding(manager, "bm-star");
        Assert.Equal(Tenant.AgnosticTenantId, binding.TenantId);
    }

    [Fact]
    public async Task BindBookmarks_NullStoredId_UsesAmbientTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new CountingMqttClientFactory();
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(tenant))
            await manager.BindBookmarksAsync([Bookmark("bm-null", tenantId: null, ["a/topic"])]);

        var binding = BookmarkBinding(manager, "bm-null");
        Assert.Equal("tenant-a", binding.TenantId);
        Assert.Same(tenant, binding.Tenant);
    }

    [Fact]
    public async Task BindTriggers_NullStoredId_UsesAmbientTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new CountingMqttClientFactory();
        var tenant = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        var root = new WriteLine("x") { Id = "root" };
        var workflow = new Workflow { Identity = new WorkflowIdentity("def", 1, "v1", "def"), Root = root };
        var node = new ActivityNode(root, "root");
        var graph = new WorkflowGraph(workflow, node, [node]);
        var definitions = Substitute.For<IWorkflowDefinitionService>();
        definitions.FindWorkflowGraphAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(graph);

        using var services = new ServiceCollection().AddSingleton(definitions).BuildServiceProvider();
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(tenant))
            await manager.BindTriggersAsync([MqttTrigger(tenantId: null)]);

        var binding = TriggerBinding(manager, "t-null");
        Assert.Equal("tenant-a", binding.TenantId);
        Assert.Same(tenant, binding.Tenant);
    }

    [Fact]
    public async Task TenancyEnabled_UnmappedSoleListener_IsDroppedAndLogged()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var logger = new ListLogger();
        var (handler, subscriber) = CreateHandler(accessor, seen, logger: logger, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Empty(seen);
        Assert.Contains(logger.Messages, message => message.Contains("TopicTenantMappings", StringComparison.Ordinal));
        Assert.Contains(logger.Messages, message => message.Contains("AllowUnmappedSoleListener", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TenancyEnabled_UnmappedSoleListener_WarnsOnceAcrossHandlerInstances()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var logger = new ListLogger();
        var subscriber = CreateSubscriber();
        await subscriber.BindTriggerAsync(Binding("tenant-a", ["orders"]));

        var invoker = Substitute.For<ITriggerInvoker>();
        invoker.InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                return Task.FromResult(new StartWorkflowResponse
                {
                    WorkflowInstanceId = "i",
                    Status = WorkflowStatus.Finished,
                    SubStatus = WorkflowSubStatus.Finished
                });
            });
        var tenancy = Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true });
        var mqttOptions = Microsoft.Extensions.Options.Options.Create(new MqttOptions());
        var handler1 = new TriggerMqttWorkflows(
            invoker,
            Substitute.For<IBookmarkQueue>(),
            accessor,
            mqttOptions,
            logger,
            tenancy);
        var handler2 = new TriggerMqttWorkflows(
            invoker,
            Substitute.For<IBookmarkQueue>(),
            accessor,
            mqttOptions,
            logger,
            tenancy);

        await handler1.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);
        await handler2.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Empty(seen);
        Assert.Equal(1, logger.Messages.Count(message => message.Contains("TopicTenantMappings", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TenancyEnabled_AllowUnmappedSoleListener_DeliversToSoleTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var options = new MqttOptions { AllowUnmappedSoleListener = true };
        var (handler, subscriber) = CreateHandler(accessor, seen, options, tenancyEnabled: true);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
    }

    [Fact]
    public async Task TenancyOff_UnmappedSoleListener_StillDelivers()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, subscriber) = CreateHandler(accessor, seen, tenancyEnabled: false);

        await subscriber.BindTriggerAsync(Binding("tenant-a", ["orders"]));
        await handler.HandleAsync(Notification(subscriber, "orders"), CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
    }

    [Fact]
    public async Task BindBookmarks_WhenTenancyOff_IgnoresStoredTenantId()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new CountingMqttClientFactory();
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = false }));

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Bookmark("bm-leftover", "leftover-tenant", ["a/topic"])]);

        Assert.Equal("tenant-a", BookmarkBinding(manager, "bm-leftover").TenantId);
    }

    [Fact]
    public async Task StopCurrentTenant_DoesNotRemoveSharedBinding()
    {
        var factory = new CountingMqttClientFactory();
        var accessor = new DefaultTenantAccessor();
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Bookmark("bm-star", Tenant.AgnosticTenantId, ["a/topic"])]);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await new StartMqttSubscriptionsTask(manager).StopAsync(CancellationToken.None);

        Assert.Equal(Tenant.AgnosticTenantId, BookmarkBinding(manager, "bm-star").TenantId);
    }

    [Fact]
    public void MqttFeature_ConfigureOptions_IsReadThroughRegistration()
    {
        var services = new ServiceCollection();
        var feature = new MqttFeature(new Module(services));
        feature.ConfigureOptions = options => options.AllowUnmappedSoleListener = true;
        feature.Apply();

        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<IOptions<MqttOptions>>().Value.AllowUnmappedSoleListener);
    }

    [Fact]
    public async Task StopCurrentTenant_KeepsFactoryClient_AndLaterBindDeliversOnce()
    {
        var port = FreePort();
        await using var broker = await InProcessMqttServer.StartAsync(port);

        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var gate = new DeliveryGate();
        var mqttOptions = new MqttOptions();
        mqttOptions.AddDefaultConnection(new MqttConnectionOptions
        {
            Host = "127.0.0.1",
            Port = port,
            ClientId = $"elsa-{Guid.NewGuid():N}"
        });
        mqttOptions.TopicTenantMappings["orders"] = "tenant-a";

        var queue = Substitute.For<IBookmarkQueue>();
        queue.EnqueueAsync(Arg.Any<NewBookmarkQueueItem>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                gate.Signal(seen.Count);
                return Task.CompletedTask;
            });

        var handler = new TriggerMqttWorkflows(
            Substitute.For<ITriggerInvoker>(),
            queue,
            accessor,
            Microsoft.Extensions.Options.Options.Create(mqttOptions),
            NullLogger<TriggerMqttWorkflows>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        var mediator = Substitute.For<IMediator>();
        mediator.SendAsync(Arg.Any<INotification>(), Arg.Any<CancellationToken>())
            .Returns(call => handler.HandleAsync((MqttMessageReceivedNotification)call.Arg<INotification>(), call.Arg<CancellationToken>()));
        var scope = Substitute.For<IServiceScope>();
        scope.ServiceProvider.GetService(typeof(IMediator)).Returns(mediator);
        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        scopeFactory.CreateAsyncScope().Returns(new AsyncServiceScope(scope));
        scopeFactory.CreateScope().Returns(scope);

        var factory = new Elsa.Mqtt.Services.MqttClientFactory(Microsoft.Extensions.Options.Options.Create(mqttOptions));
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(mqttOptions),
            scopeFactory,
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        try
        {
            using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await manager.BindBookmarksAsync([Bookmark("bm-a", "tenant-a", ["orders"])]);

            await PublishMqttAsync(port, "orders", "one");
            await gate.WaitAsync();
            Assert.Equal(["tenant-a"], seen);

            gate.Reset();
            using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await new StartMqttSubscriptionsTask(manager).StopAsync(CancellationToken.None);

            using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
                await manager.BindBookmarksAsync([Bookmark("bm-a2", "tenant-a", ["orders"])]);

            await PublishMqttAsync(port, "orders", "two");
            await gate.WaitAsync();
            Assert.Equal(["tenant-a", "tenant-a"], seen);
        }
        finally
        {
            await manager.StopAllAsync();
        }
    }

    [Fact]
    public async Task StopCurrentTenant_RemovesAllBindingsBeforeUnsubscribeFailure()
    {
        var accessor = new DefaultTenantAccessor();
        var factory = new ThrowingUnsubscribeMqttClientFactory();
        var manager = new MqttSubscriberManager(
            Microsoft.Extensions.Options.Options.Create(new MqttOptions()),
            Substitute.For<IServiceScopeFactory>(),
            NullLoggerFactory.Instance,
            NullLogger<MqttSubscriberManager>.Instance,
            factory,
            accessor,
            tenantsOptions: Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Bookmark("bm-a1", "tenant-a", ["a1/topic"])]);
        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Bookmark("bm-a2", "tenant-a", ["a2/topic"], "Other")]);
        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Bookmark("bm-b", "tenant-b", ["b/topic"], "Other")]);

        var subscribers = Subscribers(manager);
        var defaultSubscriber = subscribers["Default"];
        await defaultSubscriber.BindTriggerAsync(Binding("tenant-a", ["a1/trigger"]));

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await new StartMqttSubscriptionsTask(manager).StopAsync(CancellationToken.None);

        Assert.False(defaultSubscriber.TriggerBindings.ContainsKey("t-tenant-a"));
        Assert.False(defaultSubscriber.BookmarkBindings.ContainsKey("bm-a1"));
        Assert.False(subscribers["Other"].BookmarkBindings.ContainsKey("bm-a2"));
        Assert.True(subscribers["Other"].BookmarkBindings.ContainsKey("bm-b"));
    }

    private static (TriggerMqttWorkflows Handler, MqttSubscriber Subscriber) CreateHandler(
        DefaultTenantAccessor accessor,
        List<string> seen,
        MqttOptions? options = null,
        ILogger<TriggerMqttWorkflows>? logger = null,
        bool tenancyEnabled = false,
        ITenantService? tenantService = null,
        ITriggerStore? triggerStore = null)
    {
        var invoker = Substitute.For<ITriggerInvoker>();
        invoker.InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                seen.Add(accessor.TenantId);
                return Task.FromResult(new StartWorkflowResponse
                {
                    WorkflowInstanceId = "i",
                    Status = WorkflowStatus.Finished,
                    SubStatus = WorkflowSubStatus.Finished
                });
            });

        var handler = new TriggerMqttWorkflows(
            invoker,
            Substitute.For<IBookmarkQueue>(),
            accessor,
            Microsoft.Extensions.Options.Options.Create(options ?? new MqttOptions()),
            logger ?? NullLogger<TriggerMqttWorkflows>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = tenancyEnabled }),
            tenantService ?? DefaultTenantService(),
            triggerStore ?? VisibleTriggerStore());

        return (handler, CreateSubscriber());
    }

    private static ITenantService DefaultTenantService() =>
        CreateTenantService(
            Tenant.Default,
            new Tenant { Id = "tenant-a", Name = "tenant-a" },
            new Tenant { Id = "tenant-b", Name = "tenant-b" });

    private static ITenantService CreateTenantService(params Tenant[] tenants)
    {
        var map = tenants.ToDictionary(tenant => tenant.Id ?? string.Empty, StringComparer.Ordinal);
        var service = Substitute.For<ITenantService>();
        service.FindAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var id = call.Arg<string>() ?? string.Empty;
                return map.TryGetValue(id, out var tenant) ? tenant : null;
            });
        return service;
    }

    private static ITriggerStore VisibleTriggerStore()
    {
        var store = Substitute.For<ITriggerStore>();
        store.FindAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(call => new StoredTrigger { Id = call.Arg<TriggerFilter>().Id ?? "t" });
        return store;
    }

    private static ITriggerStore HideSharedFor(string tenantId, string triggerId, DefaultTenantAccessor accessor)
    {
        var store = Substitute.For<ITriggerStore>();
        store.FindAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var filter = call.Arg<TriggerFilter>();
                if (accessor.TenantId == tenantId && filter.Id == triggerId)
                    return (StoredTrigger?)null;
                return new StoredTrigger { Id = filter.Id ?? "t" };
            });
        return store;
    }

    private static MqttSubscriber CreateSubscriber() =>
        new(
            "Default",
            Substitute.For<IMqttClient>(),
            Substitute.For<IServiceScopeFactory>(),
            Substitute.For<ILogger<MqttSubscriber>>(),
            maxReconnectAttempts: 1,
            reconnectBaseDelay: TimeSpan.FromMilliseconds(1));

    private static MqttTriggerBinding Binding(string tenantId, ICollection<string> topics) =>
        new(
            new Workflow
            {
                Identity = new WorkflowIdentity(tenantId, 1, "v-" + tenantId, tenantId),
                Root = new WriteLine("x") { Id = "root" }
            },
            TriggerId: "t-" + tenantId,
            TriggerActivityId: "root",
            Stimulus: new MqttMessageReceivedStimulus { ConnectionName = "Default", Topics = topics })
        {
            Tenant = string.IsNullOrEmpty(tenantId) ? Tenant.Default : new Tenant { Id = tenantId, Name = tenantId }
        };

    private static MqttBookmarkBinding BookmarkBinding(IMqttSubscriberManager manager, string bookmarkId)
    {
        var field = typeof(MqttSubscriberManager).GetField("_subscribers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var subscribers = (System.Collections.Concurrent.ConcurrentDictionary<string, MqttSubscriber>)field.GetValue(manager)!;
        return subscribers.Values.Single().BookmarkBindings[bookmarkId];
    }

    private static System.Collections.Concurrent.ConcurrentDictionary<string, MqttSubscriber> Subscribers(IMqttSubscriberManager manager)
    {
        var field = typeof(MqttSubscriberManager).GetField("_subscribers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (System.Collections.Concurrent.ConcurrentDictionary<string, MqttSubscriber>)field.GetValue(manager)!;
    }

    private static StoredBookmark Bookmark(string id, string? tenantId, ICollection<string> topics, string connectionName = "Default") => new()
    {
        Id = id,
        Name = ActivityTypeNameHelper.GenerateTypeName<Elsa.Mqtt.Activities.MqttMessageReceived>(),
        WorkflowInstanceId = "wf-" + id,
        TenantId = tenantId,
        Payload = new MqttMessageReceivedStimulus { ConnectionName = connectionName, Topics = topics }
    };

    private static StoredTrigger MqttTrigger(string? tenantId) => new()
    {
        Id = "t-null",
        Name = ActivityTypeNameHelper.GenerateTypeName<Elsa.Mqtt.Activities.MqttMessageReceived>(),
        WorkflowDefinitionVersionId = "v1",
        ActivityId = "root",
        TenantId = tenantId,
        Payload = new MqttMessageReceivedStimulus { ConnectionName = "Default", Topics = ["a/topic"] }
    };

    private static MqttTriggerBinding TriggerBinding(IMqttSubscriberManager manager, string triggerId)
    {
        var field = typeof(MqttSubscriberManager).GetField("_subscribers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var subscribers = (System.Collections.Concurrent.ConcurrentDictionary<string, MqttSubscriber>)field.GetValue(manager)!;
        return subscribers.Values.Single().TriggerBindings[triggerId];
    }

    private static MqttMessageReceivedNotification Notification(MqttSubscriber subscriber, string topic) =>
        new(subscriber, new MqttMessage(topic, "1"));

    private static async Task PublishMqttAsync(int port, string topic, string payload)
    {
        var factory = new MQTTnet.MqttClientFactory();
        using var client = factory.CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port)
            .WithClientId($"publisher-{Guid.NewGuid():N}")
            .Build());
        await client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .Build());
        await client.DisconnectAsync();
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class DeliveryGate
    {
        private TaskCompletionSource<int> _current = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Signal(int count) => _current.TrySetResult(count);

        public void Reset() => _current = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WaitAsync() => _current.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private sealed class ListLogger : ILogger<TriggerMqttWorkflows>
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class CountingMqttClientFactory : Elsa.Mqtt.Contracts.IMqttClientFactory
    {
        public int Created { get; private set; }

        public Task<IMqttClient> CreateClientAsync(string? connectionName = null, CancellationToken cancellationToken = default)
        {
            Created++;
            return Task.FromResult(Substitute.For<IMqttClient>());
        }
    }

    private sealed class ThrowingUnsubscribeMqttClientFactory : Elsa.Mqtt.Contracts.IMqttClientFactory
    {
        public Task<IMqttClient> CreateClientAsync(string? connectionName = null, CancellationToken cancellationToken = default)
        {
            var mqttClient = Substitute.For<IMqttClient>();
            mqttClient.SubscribeAsync(Arg.Any<MqttClientSubscribeOptions>(), Arg.Any<CancellationToken>())
                .Returns((MqttClientSubscribeResult)null!);
            mqttClient.UnsubscribeAsync(Arg.Any<MqttClientUnsubscribeOptions>(), Arg.Any<CancellationToken>())
                .Returns<MqttClientUnsubscribeResult>(_ => throw new InvalidOperationException("broker down"));
            return Task.FromResult(mqttClient);
        }
    }

    private sealed class InProcessMqttServer : IAsyncDisposable
    {
        private readonly MqttServer _server;
        private InProcessMqttServer(MqttServer server) => _server = server;

        public static async Task<InProcessMqttServer> StartAsync(int port)
        {
            var options = new MqttServerOptionsBuilder()
                .WithDefaultEndpoint()
                .WithDefaultEndpointPort(port)
                .Build();
            var server = new MqttServerFactory().CreateMqttServer(options);
            await server.StartAsync();
            return new InProcessMqttServer(server);
        }

        public async ValueTask DisposeAsync()
        {
            await _server.StopAsync();
            _server.Dispose();
        }
    }
}
