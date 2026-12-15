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

        await _indexer.RepairScheduledTriggersAsync(CreateWorkflow());

        // Every tenant got its copy, and it was sent to the trigger scheduler to be scheduled.
        await _triggerStore.Received(2).ReplaceAsync(
            Arg.Is<IEnumerable<StoredTrigger>>(removed => !removed.Any()),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Count() == 1),
            Arg.Any<CancellationToken>());
        Assert.Equal(2, notifications.Count(n => n.IndexedWorkflowTriggers.AddedTriggers.Count == 1));
    }

    [Fact(DisplayName = "Repairing keeps an existing copy as it is and schedules it again from its persisted payload")]
    public async Task Repair_KeepsExistingCopyAndSchedulesItAgain()
    {
        var notifications = new List<WorkflowTriggersIndexed>();
        _notifications.SendAsync(Arg.Do<WorkflowTriggersIndexed>(notifications.Add), Arg.Any<CancellationToken>());
        AddTenant(CurrentTenantId);
        ConfigureStoresAsPublished();

        // The first index stores the current tenant's copy of the trigger.
        await _indexer.IndexTriggersAsync(CreateWorkflow("a"));
        var storedRows = _triggerStore
            .ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITriggerStore.ReplaceAsync))
            .Select(call => (IEnumerable<StoredTrigger>)call.GetArguments()[1])
            .SelectMany(x => x)
            .ToList();
        var persistedCopy = Assert.Single(storedRows);

        // The store now returns the persisted copy, while the definition derives the same trigger with a different payload.
        _triggerStore
            .FindManyAsync(Arg.Any<TriggerFilter>(), Arg.Any<CancellationToken>())
            .Returns(_ => ValueTask.FromResult<IEnumerable<StoredTrigger>>([persistedCopy]));
        var notificationsBeforeRepair = notifications.Count;
        await _indexer.RepairScheduledTriggersAsync(CreateWorkflow("b"));

        // The persisted copy was kept as it is: the re-derived payload never replaced it.
        await _triggerStore.DidNotReceive().ReplaceAsync(
            Arg.Any<IEnumerable<StoredTrigger>>(),
            Arg.Is<IEnumerable<StoredTrigger>>(added => added.Any(x => x.Hash != persistedCopy.Hash)),
            Arg.Any<CancellationToken>());

        // And it was scheduled again, from what was persisted, so that a copy whose scheduling failed after it was stored gets its job back.
        var tenantNotification = Assert.Single(
            notifications.Skip(notificationsBeforeRepair),
            n => n.IndexedWorkflowTriggers.AddedTriggers.Count > 0);
        var scheduledCopy = Assert.Single(tenantNotification.IndexedWorkflowTriggers.AddedTriggers);
        Assert.Equal(persistedCopy.Id, scheduledCopy.Id);
        Assert.Equal(persistedCopy.Hash, scheduledCopy.Hash);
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

    private static Workflow CreateWorkflow(string stimulus = "a")
    {
        var trigger = new TestTrigger
        {
            PayloadsFactory = context =>
            {
                context.TriggerName = TimerTriggerName;
                return [new TestStimulus(stimulus)];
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
