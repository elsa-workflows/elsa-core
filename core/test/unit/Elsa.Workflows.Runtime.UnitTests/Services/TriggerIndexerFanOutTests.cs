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

    private static Workflow CreateWorkflow()
    {
        var trigger = new TestTrigger
        {
            PayloadsFactory = context =>
            {
                context.TriggerName = TimerTriggerName;
                return [new TestStimulus("a")];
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
