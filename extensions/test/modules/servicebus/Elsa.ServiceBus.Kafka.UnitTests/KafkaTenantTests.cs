using System.Text;
using Confluent.Kafka;
using Elsa.Common.Multitenancy;
using Elsa.Expressions.Contracts;
using Elsa.Expressions.Models;
using Elsa.Features.Implementations;
using Elsa.ServiceBus.Kafka;
using Elsa.ServiceBus.Kafka.Activities;
using Elsa.ServiceBus.Kafka.Handlers;
using Elsa.ServiceBus.Kafka.Implementations;
using Elsa.ServiceBus.Kafka.Notifications;
using Elsa.ServiceBus.Kafka.Stimuli;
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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.ServiceBus.Kafka.UnitTests;

public class KafkaTenantTests
{
    [Fact]
    public async Task Bookmark_WithMatchingTenantHeader_RestoresThatTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: [], bookmarkTenants: seen);

        worker.BookmarkBindings["bm-a"] = Bookmark("tenant-a");
        worker.BookmarkBindings["bm-b"] = Bookmark("tenant-b");

        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
        Assert.Null(accessor.Tenant);
    }

    [Fact]
    public async Task Bookmark_WithoutMatchingTenantHeader_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: [], bookmarkTenants: seen);

        worker.BookmarkBindings["bm-a"] = Bookmark("tenant-a");
        worker.BookmarkBindings["bm-b"] = Bookmark("tenant-b");

        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.DoesNotContain("tenant-b", seen);
        Assert.Equal(["tenant-a"], seen);
    }

    [Fact]
    public async Task DefaultBookmark_RunsAsDefaultWhenNamedTenantOpenedConnection()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: [], bookmarkTenants: seen);

        worker.BookmarkBindings["bm-default"] = Bookmark(Tenant.DefaultTenantId);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", tenantId: null)), CancellationToken.None);
            Assert.Equal([Tenant.DefaultTenantId], seen);
            Assert.Equal("tenant-a", accessor.TenantId);
        }
    }

    [Fact]
    public async Task DefaultTrigger_RunsAsDefaultWhenNamedTenantOpenedConnection()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: seen, bookmarkTenants: []);

        worker.TriggerBindings["t-default"] = Trigger(Tenant.DefaultTenantId);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", tenantId: null)), CancellationToken.None);
            Assert.Equal([Tenant.DefaultTenantId], seen);
            Assert.Equal("tenant-a", accessor.TenantId);
        }
    }

    [Fact]
    public async Task Restore_UsesFinderTenantInstance()
    {
        var accessor = new DefaultTenantAccessor();
        var real = new Tenant { Id = "tenant-a", Name = "tenant-a" };
        Tenant? seen = null;
        var finder = Substitute.For<ITenantFinder>();
        finder.FindByIdAsync("tenant-a", Arg.Any<CancellationToken>()).Returns(real);
        var services = new ServiceCollection().AddSingleton(finder).BuildServiceProvider();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: [], bookmarkTenants: [], onBookmark: () => seen = accessor.Tenant, services: services);

        worker.BookmarkBindings["bm-a"] = Bookmark("tenant-a");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.Same(real, seen);
    }

    [Fact]
    public void ProduceMessage_WritesAmbientTenant_NotDefinitionIdentity()
    {
        var accessor = new DefaultTenantAccessor();
        var options = new KafkaOptions { TenantHeaderKey = "Tenant", CorrelationHeaderKey = "Correlation", WorkflowInstanceIdHeaderKey = "WorkflowInstanceId" };

        using (accessor.PushContext(new Tenant { Id = "instance-tenant", Name = "instance-tenant" }))
        {
            var headers = ProduceMessage.CreateHeaders(options, correlationId: null, isLocal: false, workflowInstanceId: "wf", accessor);
            Assert.True(headers.TryGetLastBytes("Tenant", out var tenantBytes));
            Assert.Equal("instance-tenant", Encoding.UTF8.GetString(tenantBytes));
        }

        var defaultHeaders = ProduceMessage.CreateHeaders(options, correlationId: null, isLocal: false, workflowInstanceId: "wf", accessor);
        Assert.False(defaultHeaders.TryGetLastBytes("Tenant", out _));
    }

    [Fact]
    public void ProduceMessage_WithoutTenantAccessor_DoesNotThrow()
    {
        var options = new KafkaOptions { TenantHeaderKey = "Tenant", CorrelationHeaderKey = "Correlation", WorkflowInstanceIdHeaderKey = "WorkflowInstanceId" };
        var headers = ProduceMessage.CreateHeaders(options, correlationId: null, isLocal: true, workflowInstanceId: "wf", tenantAccessor: null);
        Assert.True(headers.TryGetLastBytes("WorkflowInstanceId", out var idBytes));
        Assert.Equal("wf", Encoding.UTF8.GetString(idBytes));
        Assert.False(headers.TryGetLastBytes("Tenant", out _));
    }

    [Fact]
    public async Task WorkerManager_ResolvedFromFeatureRegistration_BindsNamedTenantBookmarkAndStopsPerTenant()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Stored("bm-a", "tenant-a")]);

        Assert.Equal("tenant-a", worker.BookmarkBindings["bm-a"].TenantId);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Stored("bm-b", "tenant-b")]);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            manager.StopWorkers();

        Assert.False(worker.Stopped);
        Assert.False(worker.BookmarkBindings.ContainsKey("bm-a"));
        Assert.True(worker.BookmarkBindings.ContainsKey("bm-b"));
        Assert.NotNull(manager.GetWorker("c1"));
    }

    [Fact]
    public async Task BindBookmarks_UsesStoredTenantId_WhenAmbientDiffers()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Stored("bm-a", "tenant-a")]);

        Assert.Equal("tenant-a", worker.BookmarkBindings["bm-a"].TenantId);
    }

    [Fact]
    public async Task BindBookmarks_AgnosticStoredId_KeepsSharedBinding()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Stored("bm-star", Tenant.AgnosticTenantId)]);

        Assert.Equal(Tenant.AgnosticTenantId, worker.BookmarkBindings["bm-star"].TenantId);
    }

    [Fact]
    public async Task BindBookmarks_NullStoredId_UsesAmbientTenant()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Stored("bm-null", tenantId: null)]);

        Assert.Equal("tenant-a", worker.BookmarkBindings["bm-null"].TenantId);
    }

    [Fact]
    public async Task BindTriggers_NullStoredId_UsesAmbientTenant()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindTriggersAsync([StoredTrigger("t-null", tenantId: null)]);

        Assert.Equal("tenant-a", worker.TriggerBindings["t-null"].TenantId);
    }

    [Theory]
    [InlineData(null, "tenant-a", "tenant-a")]
    [InlineData("", "tenant-a", "tenant-a")]
    [InlineData("*", "tenant-a", "*")]
    [InlineData("tenant-b", "tenant-a", "tenant-b")]
    public void OwnerTenantId_KeepsStoredIdWhenTenancyIsOn(string? stored, string ambient, string expected) =>
        Assert.Equal(expected, WorkerManager.OwnerTenantId(stored, ambient, tenancyEnabled: true));

    [Theory]
    [InlineData("tenant-b", "")]
    [InlineData("*", "tenant-a")]
    public void OwnerTenantId_WhenTenancyOff_IgnoresStoredId(string stored, string ambient) =>
        Assert.Equal(ambient, WorkerManager.OwnerTenantId(stored, ambient, tenancyEnabled: false));

    [Fact]
    public async Task StopWorkers_NamedTenant_RemovesOnlyThatTenantBindings()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();

        var worker = new FakeWorker();
        worker.BindTrigger(Trigger("tenant-a"));
        worker.BindTrigger(Trigger("tenant-b"));
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await manager.BindBookmarksAsync([Stored("bm-a", "tenant-a")]);
            manager.StopWorkers();
        }

        Assert.False(worker.Stopped);
        Assert.DoesNotContain(worker.TriggerBindings.Values, b => b.TenantId == "tenant-a");
        Assert.Contains(worker.TriggerBindings.Values, b => b.TenantId == "tenant-b");
    }

    [Fact]
    public async Task StopWorkers_LastTenant_StopsTheSharedConsumer_AndKeepsWorkers()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        worker.BindTrigger(Trigger("tenant-a"));
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await manager.BindBookmarksAsync([Stored("bm-a", "tenant-a")]);
            manager.StopWorkers();
        }

        Assert.True(worker.Stopped);
        Assert.NotNull(manager.GetWorker("c1"));
    }

    [Fact]
    public async Task StopWorkers_DefaultTenant_OnMultiTenantHost_DoesNotStopOtherWorkers()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        worker.BindTrigger(Trigger(Tenant.DefaultTenantId));
        worker.BindTrigger(Trigger("tenant-a"));
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Stored("bm-a", "tenant-a")]);

        manager.StopWorkers();

        Assert.False(worker.Stopped);
        Assert.DoesNotContain(worker.TriggerBindings.Values, b => b.TenantId == Tenant.DefaultTenantId);
        Assert.Contains(worker.TriggerBindings.Values, b => b.TenantId == "tenant-a");
        Assert.NotNull(manager.GetWorker("c1"));
    }

    [Fact]
    public async Task StopWorkers_DoesNotStopEmptyWorkerBelongingToAnotherTenant()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var emptyOther = new FakeWorker();
        SetWorkers(manager, emptyOther);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
        {
            await manager.BindBookmarksAsync([Stored("bm-a", "tenant-a")]);
            await manager.UnbindBookmarksAsync([Stored("bm-a", "tenant-a")]);
        }

        manager.StopWorkers();

        Assert.False(emptyOther.Stopped);
        Assert.NotNull(manager.GetWorker("c1"));
    }

    [Fact]
    public async Task NamedBookmark_MissingHeader_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: [], bookmarkTenants: seen);

        worker.BookmarkBindings["bm-a"] = Bookmark("tenant-a");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", tenantId: null)), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task SharedTrigger_DeliversToHeaderTenant_NotStar()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: seen, bookmarkTenants: []);

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-b")), CancellationToken.None);

        Assert.Equal(["tenant-b"], seen);
    }

    [Fact]
    public async Task SharedTrigger_UsesResolvedTenantInstance()
    {
        var accessor = new DefaultTenantAccessor();
        var real = new Tenant { Id = "tenant-b", Name = "tenant-b" };
        Tenant? seen = null;
        var (handler, worker) = CreateHandler(
            accessor,
            triggerTenants: [],
            bookmarkTenants: [],
            onTrigger: () => seen = accessor.Tenant,
            tenantService: CreateTenantService(real));

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-b")), CancellationToken.None);

        Assert.Same(real, seen);
    }

    [Fact]
    public async Task SharedTrigger_MissingHeader_DeliversToDefaultTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: seen, bookmarkTenants: []);

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", tenantId: null)), CancellationToken.None);

        Assert.Equal([Tenant.DefaultTenantId], seen);
    }

    [Fact]
    public async Task SharedTrigger_MissingHeader_WhenDefaultIsNotActive_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(
            accessor,
            triggerTenants: seen,
            bookmarkTenants: [],
            tenantService: CreateTenantService(new Tenant { Id = "tenant-a", Name = "tenant-a" }));

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", tenantId: null)), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task SharedTrigger_UnknownHeaderTenant_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: seen, bookmarkTenants: []);

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "ghost")), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task SharedTrigger_InactiveTenant_IsDropped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(
            accessor,
            triggerTenants: seen,
            bookmarkTenants: [],
            tenantService: CreateTenantService(new Tenant { Id = "tenant-a", Name = "tenant-a" }));

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-inactive")), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task SharedTrigger_RespectsTenantOverride()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(
            accessor,
            triggerTenants: seen,
            bookmarkTenants: [],
            triggerStore: HideSharedFor("tenant-a", "t-shared", accessor));

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        worker.TriggerBindings["t-a"] = Trigger("tenant-a", definitionId: "shared-def", triggerId: "t-a");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.Equal(["tenant-a"], seen);
    }

    [Fact]
    public async Task SharedTrigger_OverrideWithoutMessagingTrigger_IsSkipped()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(
            accessor,
            triggerTenants: seen,
            bookmarkTenants: [],
            triggerStore: HideSharedFor("tenant-a", "t-shared", accessor));

        worker.TriggerBindings["t-shared"] = Trigger(Tenant.AgnosticTenantId, definitionId: "shared-def", triggerId: "t-shared");
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task DefaultTrigger_WithNamedHeader_RunsAsDefault()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(accessor, triggerTenants: seen, bookmarkTenants: []);

        worker.TriggerBindings["t-default"] = Trigger(Tenant.DefaultTenantId);
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.Equal([Tenant.DefaultTenantId], seen);
    }

    [Fact]
    public async Task DefaultTrigger_StrictOption_DropsNamedHeader()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var (handler, worker) = CreateHandler(
            accessor,
            triggerTenants: seen,
            bookmarkTenants: [],
            kafkaOptions: new KafkaOptions { TenantHeaderKey = "Tenant", RequireEmptyTenantHeaderForDefaultBindings = true });

        worker.TriggerBindings["t-default"] = Trigger(Tenant.DefaultTenantId);
        await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-a")), CancellationToken.None);

        Assert.Empty(seen);
    }

    [Fact]
    public async Task Predicate_EvaluatesInBindingTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var seen = new List<string>();
        var evaluator = Substitute.For<IExpressionEvaluator>();
        evaluator.EvaluateAsync<bool>(Arg.Any<Expression>(), Arg.Any<ExpressionExecutionContext>(), Arg.Any<ExpressionEvaluatorOptions>())
            .Returns(call =>
            {
                seen.Add(accessor.TenantId);
                return true;
            });

        var (handler, worker) = CreateHandler(accessor, triggerTenants: [], bookmarkTenants: [], expressionEvaluator: evaluator);
        worker.TriggerBindings["t-b"] = Trigger("tenant-b", triggerId: "t-b") with
        {
            Stimulus = new MessageReceivedStimulus
            {
                ConsumerDefinitionId = "c1",
                Topics = ["orders"],
                Predicate = new Expression("JavaScript", "true")
            }
        };

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await handler.HandleAsync(new TransportMessageReceived(worker, Message("orders", "tenant-b")), CancellationToken.None);

        Assert.Equal(["tenant-b"], seen);
    }

    [Fact]
    public async Task BindTriggers_AgnosticStoredId_KeepsSharedBinding_WhenAnotherTenantRemains()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindTriggersAsync([StoredTrigger("t-star", Tenant.AgnosticTenantId)]);
        using (accessor.PushContext(new Tenant { Id = "tenant-b", Name = "tenant-b" }))
            await manager.BindBookmarksAsync([Stored("bm-b", "tenant-b")]);

        Assert.Equal(Tenant.AgnosticTenantId, worker.TriggerBindings["t-star"].TenantId);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            manager.StopWorkers();

        Assert.True(worker.TriggerBindings.ContainsKey("t-star"));
        Assert.True(worker.BookmarkBindings.ContainsKey("bm-b"));
        Assert.False(worker.Stopped);
    }

    [Fact]
    public async Task StopWorkers_LastTenant_WithSharedTrigger_StopsTheConsumer()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindTriggersAsync([StoredTrigger("t-star", Tenant.AgnosticTenantId)]);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            manager.StopWorkers();

        Assert.True(worker.Stopped);
    }

    [Fact]
    public async Task BindBookmarks_WhenTenancyOff_IgnoresStoredTenantId()
    {
        var accessor = new DefaultTenantAccessor();
        using var services = CreateWorkerManagerServices(accessor, tenancyEnabled: false);
        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new FakeWorker();
        SetWorkers(manager, worker);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.BindBookmarksAsync([Stored("bm-leftover", "leftover-tenant")]);

        Assert.Equal("tenant-a", worker.BookmarkBindings["bm-leftover"].TenantId);
    }

    [Fact]
    public void KafkaFeature_ConfigureOptions_IsReadThroughRegistration()
    {
        var services = new ServiceCollection();
        var feature = new KafkaFeature(new Module(services));
        feature.ConfigureOptions(options => options.RequireEmptyTenantHeaderForDefaultBindings = true);
        feature.Apply();

        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredService<IOptions<KafkaOptions>>().Value.RequireEmptyTenantHeaderForDefaultBindings);
    }

    [Fact]
    public async Task RealWorker_SurvivesCancelledTenantToken_AndStopsOnLastTenant()
    {
        var accessor = new DefaultTenantAccessor();
        var consumeStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = Substitute.For<IConsumer<string, string>>();
        consumer.Consume(Arg.Any<CancellationToken>()).Returns(call =>
        {
            var token = call.Arg<CancellationToken>();
            consumeStarted.TrySetResult(token);
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            token.ThrowIfCancellationRequested();
            return null!;
        });
        consumer.When(c => c.Close()).Do(_ => closed.TrySetResult());
        consumer.When(c => c.Dispose()).Do(_ => closed.TrySetResult());

        var definition = new ConsumerDefinition { Id = "c1", Name = "c1" };
        var enumerator = Substitute.For<IConsumerDefinitionEnumerator>();
        enumerator.EnumerateAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IEnumerable<ConsumerDefinition>>([definition]));
        var hasher = Substitute.For<IHasher>();
        hasher.Hash(Arg.Any<object?[]>()).Returns("hash");

        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ITenantAccessor>(accessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddSingleton<IHasher>(hasher)
            .AddSingleton(enumerator)
            .AddSingleton<IWorkerManager, WorkerManager>()
            .BuildServiceProvider();

        var manager = (WorkerManager)services.GetRequiredService<IWorkerManager>();
        var worker = new Worker<string, string>(
            new WorkerContext(services.GetRequiredService<IServiceScopeFactory>(), definition),
            consumer,
            NullLogger<Worker<string, string>>.Instance);
        SetWorkers(manager, worker);
        using var tenantCts = new CancellationTokenSource();

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            await manager.UpdateWorkersAsync(tenantCts.Token);

        var consumeToken = await consumeStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await tenantCts.CancelAsync();
        Assert.False(consumeToken.IsCancellationRequested);
        Assert.False(closed.Task.IsCompleted);

        using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            manager.StopWorkers();

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static ServiceProvider CreateWorkerManagerServices(DefaultTenantAccessor accessor)
    {
        var root = new WriteLine("x") { Id = "root" };
        var workflow = new Workflow { Identity = new WorkflowIdentity("def", 1, "v1", "def"), Root = root };
        var node = new ActivityNode(root, "root");
        var graph = new WorkflowGraph(workflow, node, [node]);
        var definitions = Substitute.For<IWorkflowDefinitionService>();
        definitions.FindWorkflowGraphAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(graph);

        return new ServiceCollection()
            .AddSingleton<IHasher>(Substitute.For<IHasher>())
            .AddSingleton<ITenantAccessor>(accessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = true)
            .AddSingleton(definitions)
            .AddSingleton<IWorkerManager, WorkerManager>()
            .BuildServiceProvider();
    }

    private static ServiceProvider CreateWorkerManagerServices(DefaultTenantAccessor accessor, bool tenancyEnabled)
    {
        var root = new WriteLine("x") { Id = "root" };
        var workflow = new Workflow { Identity = new WorkflowIdentity("def", 1, "v1", "def"), Root = root };
        var node = new ActivityNode(root, "root");
        var graph = new WorkflowGraph(workflow, node, [node]);
        var definitions = Substitute.For<IWorkflowDefinitionService>();
        definitions.FindWorkflowGraphAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(graph);

        return new ServiceCollection()
            .AddSingleton<IHasher>(Substitute.For<IHasher>())
            .AddSingleton<ITenantAccessor>(accessor)
            .Configure<TenantsOptions>(options => options.IsEnabled = tenancyEnabled)
            .AddSingleton(definitions)
            .AddSingleton<IWorkerManager, WorkerManager>()
            .BuildServiceProvider();
    }

    private static void SetWorkers(WorkerManager manager, IWorker worker)
    {
        var field = typeof(WorkerManager).GetProperty("Workers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        field.SetValue(manager, new Dictionary<string, IWorker> { [worker.ConsumerDefinition.Id] = worker });
    }

    private static (TriggerWorkflows Handler, FakeWorker Worker) CreateHandler(
        DefaultTenantAccessor accessor,
        List<string> triggerTenants,
        List<string> bookmarkTenants,
        Action? onBookmark = null,
        Action? onTrigger = null,
        IServiceProvider? services = null,
        IExpressionEvaluator? expressionEvaluator = null,
        KafkaOptions? kafkaOptions = null,
        ITenantService? tenantService = null,
        ITriggerStore? triggerStore = null)
    {
        var invoker = Substitute.For<ITriggerInvoker>();
        invoker.InvokeAsync(Arg.Any<InvokeTriggerRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                triggerTenants.Add(accessor.TenantId);
                onTrigger?.Invoke();
                return Task.FromResult(new StartWorkflowResponse
                {
                    WorkflowInstanceId = "i",
                    Status = WorkflowStatus.Finished,
                    SubStatus = WorkflowSubStatus.Finished
                });
            });

        var queue = Substitute.For<IBookmarkQueue>();
        queue.EnqueueAsync(Arg.Any<NewBookmarkQueueItem>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                bookmarkTenants.Add(accessor.TenantId);
                onBookmark?.Invoke();
                return Task.CompletedTask;
            });

        if (services == null)
        {
            var collection = new ServiceCollection();
            collection.AddSingleton(tenantService ?? DefaultTenantService());
            collection.AddSingleton(triggerStore ?? VisibleTriggerStore());
            services = collection.BuildServiceProvider();
        }

        var handler = new TriggerWorkflows(
            invoker,
            queue,
            new NullCorrelationStrategy(),
            Substitute.For<IWorkflowInstanceStore>(),
            Substitute.For<IWorkflowDefinitionService>(),
            Substitute.For<IVariablePersistenceManager>(),
            expressionEvaluator ?? Substitute.For<IExpressionEvaluator>(),
            Microsoft.Extensions.Options.Options.Create(kafkaOptions ?? new KafkaOptions { TenantHeaderKey = "Tenant" }),
            accessor,
            services,
            NullLogger<TriggerWorkflows>.Instance);

        return (handler, new FakeWorker());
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

    private static TriggerBinding Trigger(string tenantId, string? definitionId = null, string? triggerId = null) =>
        new(
            new Workflow { Identity = new WorkflowIdentity(definitionId ?? tenantId, 1, "v-" + tenantId, tenantId), Root = new WriteLine("x") { Id = "root" } },
            triggerId ?? ("t-" + tenantId),
            "root",
            new MessageReceivedStimulus { ConsumerDefinitionId = "c1", Topics = ["orders"] },
            tenantId);

    private static BookmarkBinding Bookmark(string tenantId) =>
        new("instance-" + tenantId, null, "bm-" + tenantId,
            new MessageReceivedStimulus { ConsumerDefinitionId = "c1", Topics = ["orders"] },
            tenantId);

    private static StoredBookmark Stored(string id, string? tenantId) => new()
    {
        Id = id,
        Name = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>(),
        WorkflowInstanceId = "instance-" + id,
        TenantId = tenantId,
        Payload = new MessageReceivedStimulus { ConsumerDefinitionId = "c1", Topics = ["orders"] }
    };

    private static StoredTrigger StoredTrigger(string id, string? tenantId) => new()
    {
        Id = id,
        Name = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>(),
        WorkflowDefinitionVersionId = "v1",
        ActivityId = "root",
        TenantId = tenantId,
        Payload = new MessageReceivedStimulus { ConsumerDefinitionId = "c1", Topics = ["orders"] }
    };

    private static KafkaTransportMessage Message(string topic, string? tenantId)
    {
        var headers = new Dictionary<string, byte[]>();
        if (tenantId != null)
            headers["Tenant"] = Encoding.UTF8.GetBytes(tenantId);
        return new KafkaTransportMessage("k", "v", topic, headers);
    }

    private sealed class FakeWorker : IWorker
    {
        public ConsumerDefinition ConsumerDefinition { get; } = new() { Id = "c1", Name = "c1" };
        public IDictionary<string, BookmarkBinding> BookmarkBindings { get; } = new Dictionary<string, BookmarkBinding>();
        public IDictionary<string, TriggerBinding> TriggerBindings { get; } = new Dictionary<string, TriggerBinding>();
        public bool Stopped { get; private set; }
        public void Start(CancellationToken cancellationToken) { }
        public void Stop() => Stopped = true;
        public void BindTrigger(TriggerBinding binding) => TriggerBindings[binding.TriggerId] = binding;
        public void BindBookmark(BookmarkBinding binding) => BookmarkBindings[binding.BookmarkId] = binding;
        public void RemoveTriggers(IEnumerable<string> triggerIds)
        {
            foreach (var id in triggerIds)
                TriggerBindings.Remove(id);
        }
        public void RemoveBookmarks(IEnumerable<string> bookmarkIds)
        {
            foreach (var id in bookmarkIds)
                BookmarkBindings.Remove(id);
        }
        public void Dispose() { }
    }
}
