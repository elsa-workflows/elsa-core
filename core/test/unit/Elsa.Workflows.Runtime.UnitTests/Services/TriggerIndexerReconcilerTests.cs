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
/// Characterises how the reconcile operations for tenant-agnostic ("*") workflow definitions are reached (#9353): callers resolve
/// <see cref="ISharedTriggerReconciler"/> rather than downcasting to Elsa's <see cref="TriggerIndexer"/>, so a host that registers a
/// custom <see cref="ITriggerIndexer"/> still gets the reconcile when its indexer implements the interface, and skips it with a warning
/// when it does not, instead of having a second indexer constructed for it.
/// </summary>
[Collection(SharedTriggerReconcilerWarningCollection.Name)]
public class TriggerIndexerReconcilerTests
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

    public TriggerIndexerReconcilerTests()
    {
        _typeRegistry = SerializationTypeRegistry.CreateDefault();
        _hasher = new StimulusHasher(new Hasher(_typeRegistry));
        _activityRegistry.Find(Arg.Any<string>(), Arg.Any<int>()).Returns(new ActivityDescriptor());
        _identityGenerator.GenerateId().Returns(_ => Guid.NewGuid().ToString("N"));

        _distributedLock
            .AcquireAsync(Arg.Any<TimeSpan?>(), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<IDistributedSynchronizationHandle>(new NoopDistributedSynchronizationHandle()));
        _distributedLockProvider.CreateLock(Arg.Any<string>()).Returns(_distributedLock);

        _tenantAccessor.TenantId.Returns(CurrentTenantId);
        _tenantAccessor.PushContext(Arg.Any<Tenant?>()).Returns(new TestDisposable());

        _rootServices.GetService(typeof(IWorkflowDefinitionStore)).Returns(Substitute.For<IWorkflowDefinitionStore>());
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

    [Fact(DisplayName = "A custom trigger indexer that implements the reconciler interface still gets the per-tenant fan-out")]
    public async Task PublishWithCustomReconcilingIndexer_FansOutThroughIt()
    {
        var customIndexer = new CustomReconcilingIndexer();
        AddTenant("tenant-1", customIndexer);
        AddTenant(CurrentTenantId, customIndexer);

        var result = await _indexer.IndexTriggersAsync(CreateWorkflow());

        // The fan-out ran through the custom reconciler for both tenants, with the trigger derived from the version.
        Assert.Equal(2, customIndexer.ReconcileTenantCopiesCalls.Count);
        Assert.All(customIndexer.ReconcileTenantCopiesCalls, calls => Assert.Single(calls));
        Assert.Empty(result.AddedTriggers);
        Assert.Empty(result.RemovedTriggers);
    }

    [Fact(DisplayName = "A custom trigger indexer that does not reconcile shared definitions skips the fan-out instead of getting a second indexer")]
    public async Task PublishWithCustomNonReconcilingIndexer_SkipsTheFanOut()
    {
        var customIndexer = Substitute.For<ITriggerIndexer>();
        AddTenant("tenant-1", customIndexer);
        AddTenant(CurrentTenantId, customIndexer);

        // An unscheduled trigger, so that the publish still produces the shared row that Elsa's own indexer reconciles at the root.
        var result = await _indexer.IndexTriggersAsync(CreateWorkflow(triggerName: "Test.Http"));

        // The publish succeeds, its shared row is in place, and no tenant got a copy of anything.
        var added = Assert.Single(result.AddedTriggers);
        Assert.Equal(Tenant.AgnosticTenantId, added.TenantId);
        await _triggerStore.DidNotReceive().ReplaceAsync(
            Arg.Any<IEnumerable<StoredTrigger>>(),
            Arg.Is<IEnumerable<StoredTrigger>>(triggers => triggers.Any() && triggers.Single().TenantId != Tenant.AgnosticTenantId),
            Arg.Any<CancellationToken>());
        await customIndexer.DidNotReceiveWithAnyArgs().IndexTriggersAsync(default(WorkflowDefinition)!, default);
    }

    [Fact(DisplayName = "The reconciler is resolved from an indexer that implements the interface, and not from one that does not")]
    public void AsSharedTriggerReconciler_ResolvesByInterface()
    {
        var indexer = CreateIndexer(_rootServices);
        Assert.Same(indexer, TriggerIndexer.AsSharedTriggerReconciler(indexer, null));
        Assert.Null(TriggerIndexer.AsSharedTriggerReconciler(Substitute.For<ITriggerIndexer>(), null));
    }

    [Fact(DisplayName = "A skip for a non-reconciling indexer warns once, with the indexer's type")]
    public void AsSharedTriggerReconciler_WarnsOnceForANonReconcilingIndexer()
    {
        // The warning is once per process, so clear the flag first to be independent of the test order.
        TriggerIndexer.ResetSharedReconcilerWarningForTests();
        var logger = new CapturingLogger();
        var customIndexer = Substitute.For<ITriggerIndexer>();

        Assert.Null(TriggerIndexer.AsSharedTriggerReconciler(customIndexer, logger));
        Assert.Null(TriggerIndexer.AsSharedTriggerReconciler(Substitute.For<ITriggerIndexer>(), logger));

        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains(customIndexer.GetType().FullName!, warning.Message);
    }

    private TriggerIndexer _indexer => CreateIndexer(_rootServices);

    private void AddTenant(string tenantId, ITriggerIndexer? customIndexer = null)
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
        services.GetService(typeof(ITriggerIndexer)).Returns(customIndexer ?? CreateIndexer(services));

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

    /// <summary>
    /// A custom trigger indexer that reconciles the triggers of tenant-agnostic definitions itself, as a host that extends Elsa would:
    /// it implements <see cref="ISharedTriggerReconciler"/> and records the per-tenant reconcile calls it receives.
    /// </summary>
    private sealed class CustomReconcilingIndexer : ITriggerIndexer, ISharedTriggerReconciler
    {
        public List<IReadOnlyCollection<StoredTrigger>> ReconcileTenantCopiesCalls { get; } = [];

        public Task<IndexedWorkflowTriggers?> ReconcileTenantCopiesForCurrentTenantAsync(Workflow sharedWorkflow, IReadOnlyCollection<StoredTrigger> scheduledTriggers, CancellationToken cancellationToken)
        {
            ReconcileTenantCopiesCalls.Add(scheduledTriggers);
            return Task.FromResult<IndexedWorkflowTriggers?>(new(sharedWorkflow, [], [], []));
        }

        public Task<IndexedWorkflowTriggers?> RepairMissingTenantCopiesAsync(Workflow sharedWorkflow, IReadOnlyCollection<StoredTrigger> scheduledTriggers, CancellationToken cancellationToken) =>
            Task.FromResult<IndexedWorkflowTriggers?>(null);

        public Task DeleteTenantCopiesAsync(TriggerFilter copyFilter, bool requireCompleteCleanup, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReconcileSharedDefinitionsOnActivationAsync(IReadOnlySet<string> indexedVersionIds, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ReconcileTenantCopiesAfterDeletionAsync(IEnumerable<string> definitionIds, bool replaceExistingCopies, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void ForgetSharedDefinitionVersion(string workflowDefinitionVersionId) { }
        public Task<IndexedWorkflowTriggers> IndexTriggersAsync(WorkflowDefinition definition, bool allTenants, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteTriggersAsync(TriggerFilter filter, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IndexedWorkflowTriggers> IndexTriggersAsync(WorkflowDefinition definition, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IndexedWorkflowTriggers> IndexTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IndexedWorkflowTriggers?> RepairScheduledTriggersAsync(Workflow workflow, CancellationToken cancellationToken = default) => Task.FromResult<IndexedWorkflowTriggers?>(null);
        public Task<IEnumerable<StoredTrigger>> GetTriggersAsync(Workflow workflow, CancellationToken cancellationToken) => Task.FromResult<IEnumerable<StoredTrigger>>([]);
    }

    private sealed class CapturingLogger : ILogger<TriggerIndexer>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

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
