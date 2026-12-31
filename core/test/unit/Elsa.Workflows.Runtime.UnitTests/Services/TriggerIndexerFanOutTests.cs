using Elsa.Common.DistributedHosting;
using Elsa.Common.DistributedHosting.DistributedLocks;
using Elsa.Common.Multitenancy;
using Elsa.Common.Serialization;
using Elsa.Expressions.Contracts;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Tenants.Options;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;
using Elsa.Workflows.Runtime.Options;
using Elsa.Workflows.Runtime.Stores;
using Medallion.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

/// <summary>
/// Characterises how <see cref="TriggerIndexer"/> reconciles the scheduled copies of a tenant-agnostic workflow definition across tenants
/// when it is published: a tenant that cannot be reconciled is logged by name, every tenant is still tried, and the publish fails after the
/// fan-out instead of leaving the change half-applied silently.
/// </summary>
public class TriggerIndexerFanOutTests
{
    private const string DefinitionId = "definition-1";
    private const string VersionId = "definition-1:1";
    private const string CurrentTenantId = "tenant-2";
    private const string TimerTriggerName = "Elsa.Timer";

    private readonly IStimulusHasher _hasher;
    private readonly IActivityRegistry _activityRegistry = Substitute.For<IActivityRegistry>();
    private readonly IIdentityGenerator _identityGenerator = Substitute.For<IIdentityGenerator>();
    private readonly ISerializationTypeRegistry _typeRegistry;
    private readonly ITriggerStore _triggerStore = Substitute.For<ITriggerStore>();
    private readonly IWorkflowDefinitionService _definitionService = Substitute.For<IWorkflowDefinitionService>();
    private readonly INotificationSender _notifications = Substitute.For<INotificationSender>();
    private readonly IServiceProvider _rootServices = Substitute.For<IServiceProvider>();
    private readonly ITenantService _tenantService = Substitute.For<ITenantService>();
    private readonly ITenantScopeFactory _tenantScopeFactory = Substitute.For<ITenantScopeFactory>();
    private readonly ITenantAccessor _tenantAccessor = Substitute.For<ITenantAccessor>();
    private readonly IDistributedLock _distributedLock = Substitute.For<IDistributedLock>();
    private readonly IDistributedLockProvider _distributedLockProvider = Substitute.For<IDistributedLockProvider>();
    private readonly CapturingLogger _logger = new();
    private readonly List<Tenant> _tenants = [];
    private readonly Dictionary<string, IServiceProvider> _tenantServices = new();
    private readonly Dictionary<string, IWorkflowDefinitionStore> _tenantDefinitionStores = new();
    private readonly IWorkflowDefinitionStore _rootDefinitionStore = Substitute.For<IWorkflowDefinitionStore>();

    public TriggerIndexerFanOutTests()
    {
        _typeRegistry = SerializationTypeRegistry.CreateDefault();
        _hasher = new StimulusHasher(new Hasher(_typeRegistry));
        _activityRegistry.Find(Arg.Any<string>(), Arg.Any<int>()).Returns(new ActivityDescriptor());
        _identityGenerator.GenerateId().Returns(_ => Guid.NewGuid().ToString("N"));

        // The indexer composes the provider API: it creates the lock by name and acquires it, and never blocks the publish.
        _distributedLock
            .AcquireAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<IDistributedSynchronizationHandle>(new NoopDistributedSynchronizationHandle()));
        _distributedLockProvider.CreateLock(Arg.Any<string>()).Returns(_distributedLock);

        // The publishing tenant sees its own copies reconciled last, and receives the result of the fan-out.
        _tenantAccessor.TenantId.Returns(CurrentTenantId);
        _tenantAccessor.PushContext(Arg.Any<Tenant?>()).Returns(new TestDisposable());

        _rootServices.GetService(typeof(IWorkflowDefinitionStore)).Returns(_rootDefinitionStore);
        _rootServices.GetService(typeof(ITenantAccessor)).Returns(_tenantAccessor);
        _rootServices.GetService(typeof(ITenantService)).Returns(_tenantService);
        _rootServices.GetService(typeof(ITenantScopeFactory)).Returns(_tenantScopeFactory);
        _tenantService.ListAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult<IEnumerable<Tenant>>(_tenants.ToArray()));
        _tenantScopeFactory
            .CreateScope(Arg.Any<Tenant?>())
            .Returns(call => new TenantScope(new TestServiceScope(_tenantServices[call.Arg<Tenant>().Id.NormalizeTenantId()]), _tenantAccessor, call.Arg<Tenant>()));
        _triggerStore.FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult<IEnumerable<StoredTrigger>>([]));

        var tenantsOptions = Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true });
        _rootServices.GetService(typeof(Microsoft.Extensions.Options.IOptions<TenantsOptions>)).Returns(tenantsOptions);
        _rootServices.GetService(typeof(Microsoft.Extensions.Options.IOptions<RuntimeOptions>)).Returns(Microsoft.Extensions.Options.Options.Create(CreateRuntimeOptions()));
    }

    [Fact(DisplayName = "A tenant that cannot be reconciled is logged and fails the publish after every tenant was tried")]
    public async Task PublishWithFailingTenant_TriesEveryTenantThenThrows()
    {
        AddTenant("tenant-1");
        AddTenant(CurrentTenantId);
        const string failure = "The database of tenant-1 is unreachable.";
        _tenantDefinitionStores["tenant-1"]
            .WhenForAnyArgs(x => x.AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException(failure));
        _tenantDefinitionStores[CurrentTenantId].AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _tenantDefinitionStores[CurrentTenantId]
            .FindSummariesAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<WorkflowDefinitionSummary>>([]));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _indexer.IndexTriggersAsync(CreateWorkflow()));

        Assert.Equal(failure, exception.Message);

        // The healthy tenant was still reconciled after the other one failed.
        await _triggerStore.Received(1).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1),
            Arg.Any<CancellationToken>());

        // The failed tenant is named in the logs, together with the note that the change was only partly applied.
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("tenant-1"));
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("only partly applied"));
    }

    [Fact(DisplayName = "Failing tenants are named in one AggregateException after every tenant was tried")]
    public async Task PublishWithTwoFailingTenants_ThrowsAggregateExceptionNamingBoth()
    {
        AddTenant("tenant-1");
        AddTenant("tenant-3");
        AddTenant(CurrentTenantId);
        _tenantDefinitionStores["tenant-1"]
            .WhenForAnyArgs(x => x.AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("The database of tenant-1 is unreachable."));
        _tenantDefinitionStores["tenant-3"]
            .WhenForAnyArgs(x => x.AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("The database of tenant-3 is unreachable."));
        _tenantDefinitionStores[CurrentTenantId].AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
        _tenantDefinitionStores[CurrentTenantId]
            .FindSummariesAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<WorkflowDefinitionSummary>>([]));

        var exception = await Assert.ThrowsAsync<AggregateException>(() => _indexer.IndexTriggersAsync(CreateWorkflow()));

        Assert.Equal(2, exception.InnerExceptions.Count);
        Assert.Contains(exception.InnerExceptions, e => e.Message.Contains("tenant-1"));
        Assert.Contains(exception.InnerExceptions, e => e.Message.Contains("tenant-3"));

        // The healthy tenant was still reconciled, and both failed tenants were named in the logs.
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("tenant-1, tenant-3"));
    }

    [Fact(DisplayName = "Publishing to tenants that are all reconciled succeeds and indexes the copies of every tenant")]
    public async Task PublishWithHealthyTenants_ReconcilesEveryTenant()
    {
        AddTenant("tenant-1");
        AddTenant(CurrentTenantId);
        foreach (var store in _tenantDefinitionStores.Values)
        {
            store.AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
            store.FindSummariesAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IEnumerable<WorkflowDefinitionSummary>>([]));
        }

        var result = await _indexer.IndexTriggersAsync(CreateWorkflow());

        // The result carries the current tenant's copies, and both tenants got theirs.
        Assert.Single(result.AddedTriggers);
        await _triggerStore.Received(2).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Repairing a partly published definition creates the copies of every tenant and schedules them")]
    public async Task Repair_CreatesMissingCopiesOfEveryTenant()
    {
        var notifications = new List<WorkflowTriggersIndexed>();
        _notifications.SendAsync(Arg.Do<WorkflowTriggersIndexed>(notifications.Add), Arg.Any<CancellationToken>());
        AddTenant("tenant-1");
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();

        await RepairAsync(CreateWorkflow());

        // Every tenant got its copy, and it was sent to the trigger scheduler to be scheduled.
        await _triggerStore.Received(2).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1),
            Arg.Any<CancellationToken>());
        Assert.Equal(2, notifications.Count(n => n.IndexedWorkflowTriggers.AddedTriggers.Count == 1));
    }

    [Fact(DisplayName = "Repairing leaves the copy of a timer that already fired, and its schedule, alone")]
    public async Task Repair_LeavesTimerThatAlreadyFiredAlone()
    {
        var notifications = new List<WorkflowTriggersIndexed>();
        _notifications.SendAsync(Arg.Do<WorkflowTriggersIndexed>(notifications.Add), Arg.Any<CancellationToken>());
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();
        var hourly = TimeSpan.FromHours(1);

        // The copy was stored when the definition was published two hours ago, so its start time has passed and the timer already fired.
        var persistedCopy = (await IndexAndGetStoredCopies(new TestTimerPayload(DateTimeOffset.UtcNow.AddHours(-2), hourly))).Single();
        var notificationsBeforeRepair = notifications.Count;
        _triggerStore.ClearReceivedCalls();

        // Deriving the timer again gives it a new start time.
        await RepairAsync(CreateWorkflow([new TestTimerPayload(DateTimeOffset.UtcNow.AddHours(1), hourly)]));

        // The copy is neither replaced nor sent to the trigger scheduler, so its job keeps running as it was.
        await _triggerStore.DidNotReceive().ReplaceAsync(
            Arg.Any<IEnumerable<StoredTrigger>>(),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Any()),
            Arg.Any<CancellationToken>());
        Assert.DoesNotContain(notifications.Skip(notificationsBeforeRepair), n => n.IndexedWorkflowTriggers.AddedTriggers.Count > 0 || n.IndexedWorkflowTriggers.RemovedTriggers.Count > 0);
        Assert.Contains(notifications.Skip(notificationsBeforeRepair), n => n.IndexedWorkflowTriggers.UnchangedTriggers.Any(x => x.Id == persistedCopy.Id));
    }

    [Fact(DisplayName = "Repairing a definition with two timers on one activity adds only the copy that is missing")]
    public async Task Repair_WithTwoTimersOnOneActivity_AddsOnlyTheMissingCopy()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();
        var startAt = DateTimeOffset.UtcNow.AddHours(-2);
        var storedCopies = await IndexAndGetStoredCopies(new TestTimerPayload(startAt, TimeSpan.FromHours(1)), new TestTimerPayload(startAt, TimeSpan.FromHours(2)));
        var hourlyCopy = storedCopies.Single(x => ((TestTimerPayload)x.Payload!).Interval == TimeSpan.FromHours(1));

        // Only the hourly copy was stored; the two-hourly one is missing.
        _triggerStore
            .FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult<IEnumerable<StoredTrigger>>([hourlyCopy]));
        _triggerStore.ClearReceivedCalls();
        var now = DateTimeOffset.UtcNow;

        await RepairAsync(CreateWorkflow([new TestTimerPayload(now, TimeSpan.FromHours(1)), new TestTimerPayload(now, TimeSpan.FromHours(2))]));

        // The two-hourly copy is added, and the hourly copy is kept.
        await _triggerStore.Received(1).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1 && ((TestTimerPayload)added.Single().Payload!).Interval == TimeSpan.FromHours(2)),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Repairing restores a missing shared row of an unscheduled trigger when the host grants the shared write scope")]
    public async Task Repair_WithSharedWriteGrant_RestoresMissingSharedRow()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();

        using (SharedTenantWriteScope.Enter<StoredTrigger>())
            await RepairAsync(CreateWorkflow(triggerName: "Test.Http"));

        await _triggerStore.Received(1).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1 && added.Single().TenantId == Tenant.AgnosticTenantId),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Repairing does not write shared rows without the shared write scope")]
    public async Task Repair_WithoutSharedWriteGrant_DoesNotWriteSharedRows()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();

        await RepairAsync(CreateWorkflow(triggerName: "Test.Http"));

        await _triggerStore.DidNotReceive().ReplaceAsync(
            Arg.Any<IEnumerable<StoredTrigger>>(),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Any()),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Repairing without the shared write scope still repairs the copies of the tenants")]
    public async Task Repair_WithoutSharedWriteGrant_StillAddsTenantCopies()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();

        await RepairAsync(CreateWorkflow());

        await _triggerStore.Received(1).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1 && added.Single().TenantId == CurrentTenantId),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Repairing a definition that is not tenant-agnostic leaves its triggers alone")]
    public async Task Repair_OfTenantDefinition_DoesNothing()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();
        var workflow = CreateWorkflow();
        workflow.Identity = workflow.Identity with { TenantId = CurrentTenantId };

        var result = await RepairAsync(workflow);

        Assert.Null(result);
        await _triggerStore.DidNotReceive().ReplaceAsync(Arg.Any<IEnumerable<StoredTrigger>>(), Arg.Any<IEnumerable<StoredTrigger>>(), Arg.Any<CancellationToken>());
        await _triggerStore.DidNotReceive().FindManyAsync(Arg.Is<TriggerFilter>(f => f.WorkflowDefinitionId == DefinitionId), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "A copy whose scheduling fails is unscheduled and removed again, so that a retry adds it anew")]
    public async Task ScheduleFailure_RemovesTheAddedCopy()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();
        _notifications
            .When(x => x.SendAsync(Arg.Is<WorkflowTriggersIndexed>(n => n.IndexedWorkflowTriggers.AddedTriggers.Count > 0), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("The scheduler is unavailable."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => RepairAsync(CreateWorkflow()));

        var addedCopy = (IEnumerable<StoredTrigger>)_triggerStore.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITriggerStore.ReplaceAsync))
            .Select(call => call.GetArguments()[1]!)
            .Single(added => ((IEnumerable<StoredTrigger>)added).Any());
        await _triggerStore.Received(1).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => removed.SequenceEqual(addedCopy)),
            Arg.Is<IEnumerable<StoredTrigger>>(added => !added.Any()),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "A copy whose scheduling fails is removed again even when unscheduling it also fails")]
    public async Task ScheduleAndUnscheduleFailure_StillRemovesTheAddedCopy()
    {
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();
        _notifications
            .When(x => x.SendAsync(Arg.Is<WorkflowTriggersIndexed>(n => n.IndexedWorkflowTriggers.AddedTriggers.Count > 0), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("The scheduler is unavailable."));
        _notifications
            .When(x => x.SendAsync(Arg.Is<WorkflowTriggersIndexed>(n => n.IndexedWorkflowTriggers.RemovedTriggers.Count > 0), Arg.Any<IEventPublishingStrategy?>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("The scheduler is unavailable."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => RepairAsync(CreateWorkflow()));

        await _triggerStore.Received(1).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => removed.Count() == 1),
            Arg.Is<IEnumerable<StoredTrigger>>(added => !added.Any()),
            Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Deleting a tenant-agnostic definition with required cleanup tries every tenant, then fails")]
    public async Task DeleteWithRequiredCleanup_TriesEveryTenantThenThrows()
    {
        ConfigureTenantsWithCopiesToDelete();

        using var grant = SharedTenantWriteScope.Enter<WorkflowDefinition>();
        var exception = await Assert.ThrowsAsync<AggregateException>(() => _indexer.DeleteTriggersAsync(new TriggerFilter { WorkflowDefinitionId = DefinitionId, RequireCompleteCleanup = true }));

        Assert.Equal(2, exception.InnerExceptions.Count);
        await _triggerStore.Received(2).ReplaceAsync(Arg.Is<IEnumerable<StoredTrigger>>(removed => removed.Any()), Arg.Any<IEnumerable<StoredTrigger>>(), Arg.Any<CancellationToken>());
    }

    [Fact(DisplayName = "Deleting a tenant-agnostic definition without required cleanup logs the failing tenants and does not fail")]
    public async Task DeleteWithoutRequiredCleanup_TriesEveryTenantAndDoesNotThrow()
    {
        ConfigureTenantsWithCopiesToDelete();

        using var grant = SharedTenantWriteScope.Enter<WorkflowDefinition>();
        await _indexer.DeleteTriggersAsync(new TriggerFilter { WorkflowDefinitionId = DefinitionId });

        await _triggerStore.Received(2).ReplaceAsync(Arg.Is<IEnumerable<StoredTrigger>>(removed => removed.Any()), Arg.Any<IEnumerable<StoredTrigger>>(), Arg.Any<CancellationToken>());
        Assert.Contains(_logger.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("tenant-1, tenant-3"));
    }

    /// <summary>
    /// Two other tenants hold a copy of a scheduled trigger of the tenant-agnostic definition, and removing a copy fails in both.
    /// </summary>
    private void ConfigureTenantsWithCopiesToDelete()
    {
        AddTenant("tenant-1");
        AddTenant("tenant-3");
        AddTenant(CurrentTenantId);
        _rootDefinitionStore
            .FindSummariesAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<WorkflowDefinitionSummary>>([new() { Id = VersionId, DefinitionId = DefinitionId, TenantId = Tenant.AgnosticTenantId }]));
        _definitionService.FindWorkflowGraphAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((WorkflowGraph?)null);

        StoredTrigger Copy(string tenantId) => new() { Id = $"copy-{tenantId}", WorkflowDefinitionId = DefinitionId, WorkflowDefinitionVersionId = VersionId, Name = TimerTriggerName, ActivityId = "activity", TenantId = tenantId };
        _triggerStore
            .FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult<IEnumerable<StoredTrigger>>([Copy("tenant-1"), Copy("tenant-3")]));
        _triggerStore
            .When(x => x.ReplaceAsync(Arg.Is<IEnumerable<StoredTrigger>>(removed => removed.Any()), Arg.Any<IEnumerable<StoredTrigger>>(), Arg.Any<CancellationToken>()))
            .Do(call => throw new InvalidOperationException($"The store is unavailable for {call.ArgAt<IEnumerable<StoredTrigger>>(0).Single().TenantId}."));
    }

    /// <summary>
    /// Repairs the workflow. The repair derives the triggers from the version as it is persisted, so that version materializes as the workflow.
    /// </summary>
    private Task<IndexedWorkflowTriggers?> RepairAsync(Workflow workflow)
    {
        var definition = new WorkflowDefinition { Id = workflow.Identity.Id, DefinitionId = workflow.Identity.DefinitionId, TenantId = workflow.Identity.TenantId };
        var node = new ActivityNode(new Sequence { Id = "root" }, "root");
        _rootDefinitionStore.FindAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(definition);
        _definitionService.MaterializeWorkflowAsync(definition, Arg.Any<CancellationToken>()).Returns(new WorkflowGraph(workflow, node, [node]));
        return _indexer.RepairScheduledTriggersAsync(workflow);
    }

    /// <summary>
    /// Publishes a workflow with the payloads to the current tenant, and makes the trigger store return the copies that were stored.
    /// </summary>
    private async Task<List<StoredTrigger>> IndexAndGetStoredCopies(params object[] payloads)
    {
        await _indexer.IndexTriggersAsync(CreateWorkflow(payloads));
        var storedCopies = _triggerStore
            .ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITriggerStore.ReplaceAsync))
            .SelectMany(call => (IEnumerable<StoredTrigger>)call.GetArguments()[1]!)
            .ToList();
        _triggerStore
            .FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult<IEnumerable<StoredTrigger>>(storedCopies));
        return storedCopies;
    }

    private void ConfigureStoresAsPublished()
    {
        _rootDefinitionStore.AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));

        foreach (var store in _tenantDefinitionStores.Values)
        {
            store.AnyAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(true));
            store.FindSummariesAsync(Arg.Any<WorkflowDefinitionFilter>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IEnumerable<WorkflowDefinitionSummary>>([]));
        }
    }

    private TriggerIndexer _indexer => CreateIndexer(_rootServices);

    private void AddTenant(string tenantId)
    {
        var tenant = new Tenant { Id = tenantId, Name = tenantId };
        var services = Substitute.For<IServiceProvider>();
        var definitionStore = Substitute.For<IWorkflowDefinitionStore>();
        var accessor = Substitute.For<ITenantAccessor>();
        accessor.TenantId.Returns(tenantId);

        services.GetService(typeof(IWorkflowDefinitionStore)).Returns(definitionStore);
        services.GetService(typeof(ITenantAccessor)).Returns(accessor);
        services.GetService(typeof(Microsoft.Extensions.Options.IOptions<TenantsOptions>)).Returns(Microsoft.Extensions.Options.Options.Create(new TenantsOptions { IsEnabled = true }));
        services.GetService(typeof(Microsoft.Extensions.Options.IOptions<RuntimeOptions>)).Returns(Microsoft.Extensions.Options.Options.Create(CreateRuntimeOptions()));

        var indexer = CreateIndexer(services);
        services.GetService(typeof(ITriggerIndexer)).Returns(indexer);

        _tenants.Add(tenant);
        _tenantServices[tenantId] = services;
        _tenantDefinitionStores[tenantId] = definitionStore;
    }

    private static RuntimeOptions CreateRuntimeOptions() => new() { ScheduledTriggerNames = { TimerTriggerName } };

    private TriggerIndexer CreateIndexer(IServiceProvider services) => new(
        new ActivityVisitor([], services),
        _definitionService,
        Substitute.For<IExpressionEvaluator>(),
        _identityGenerator,
        _triggerStore,
        _activityRegistry,
        _notifications,
        services,
        _hasher,
        _distributedLockProvider,
        _typeRegistry,
        Microsoft.Extensions.Options.Options.Create(new DistributedLockingOptions()),
        _logger);

    private static Workflow CreateWorkflow(object[]? payloads = null, string triggerName = TimerTriggerName)
    {
        var trigger = new TestTrigger
        {
            PayloadsFactory = context =>
            {
                context.TriggerName = triggerName;
                return payloads ?? [new TestStimulus("a")];
            }
        };
        trigger.SetCanStartWorkflow(true);
        return new(trigger)
        {
            Identity = new(DefinitionId, 1, VersionId, Tenant.AgnosticTenantId),
            Publication = new(true, true)
        };
    }

    private sealed class CapturingLogger : ILogger<TriggerIndexer>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new(logLevel, formatter(state, exception)));
        }
    }

    private sealed record LogEntry(LogLevel Level, string Message);

    /// <summary>
    /// Has the shape of the payload of a timer trigger: a start time that is set anew each time the trigger is derived, and an interval.
    /// </summary>
    private sealed record TestTimerPayload(DateTimeOffset StartAt, TimeSpan Interval);

    private sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();
        public void Dispose()
        {
        }
    }

    private sealed class TestDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class TestServiceScope(IServiceProvider serviceProvider) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = serviceProvider;
        public void Dispose() { }
    }
}
