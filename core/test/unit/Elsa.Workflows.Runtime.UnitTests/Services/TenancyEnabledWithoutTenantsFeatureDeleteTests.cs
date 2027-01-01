using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Features.Services;
using Elsa.Mediator.Contracts;
using Elsa.Tenants.Extensions;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Mappers;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using ModuleRuntimeFeature = Elsa.Workflows.Runtime.Features.WorkflowRuntimeFeature;
using ShellRuntimeFeature = Elsa.Workflows.Runtime.ShellFeatures.WorkflowRuntimeFeature;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

/// <summary>
/// A host can set <c>TenantsOptions.IsEnabled</c> and a tenants provider without installing TenantsFeature.
/// Ownership must still follow that flag, matching EF.
/// </summary>
public class TenancyEnabledWithoutTenantsFeatureDeleteTests
{
    [Fact]
    public void ClassicWorkflowRuntimeFeature_RegistersTenancyStatusFromOptions()
    {
        var services = new ServiceCollection();
        services.Configure<TenantsOptions>(options => options.IsEnabled = true);
        var module = Substitute.For<IModule>();
        module.Services.Returns(services);

        new ModuleRuntimeFeature(module).Apply();

        using var serviceProvider = services.BuildServiceProvider();
        Assert.True(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }

    [Fact]
    public void ShellWorkflowRuntimeFeature_RegistersTenancyStatusFromOptions()
    {
        var services = new ServiceCollection();
        services.Configure<TenantsOptions>(options => options.IsEnabled = true);

        new ShellRuntimeFeature().ConfigureServices(services);

        using var serviceProvider = services.BuildServiceProvider();
        Assert.True(serviceProvider.GetRequiredService<ITenancyStatus>().IsEnabled);
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot BulkDelete * or another tenant's instances")]
    public async Task BulkDeleteAsync_NamedTenantDoesNotDeleteAgnosticOrForeignRows()
    {
        await using var services = BuildHost();
        AssertEnabledWithoutTenantsFeature(services);
        var backing = services.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-own", "tenant-a"), x => x.Id);
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Instance("i-other", "tenant-b"), x => x.Id);

        using var scope = services.CreateScope();
        using var _ = PushNamedTenant(scope.ServiceProvider);
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("i-own"));
        Assert.NotNull(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-other"));
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot Delete * or another tenant's instance")]
    public async Task DeleteAsync_NamedTenantDoesNotDeleteAgnosticOrForeignRows()
    {
        await using var services = BuildHost();
        AssertEnabledWithoutTenantsFeature(services);
        var backing = services.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Instance("i-other", "tenant-b"), x => x.Id);

        using var scope = services.CreateScope();
        using var _ = PushNamedTenant(scope.ServiceProvider);
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

        var deletedStar = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-star" });
        var deletedOther = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-other" });

        Assert.False(deletedStar);
        Assert.False(deletedOther);
        Assert.NotNull(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-other"));
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot DeleteMany activity * or foreign rows")]
    public async Task DeleteManyAsync_NamedTenantDoesNotDeleteAgnosticOrForeignActivityRows()
    {
        await using var services = BuildHost();
        AssertEnabledWithoutTenantsFeature(services);
        var backing = services.GetRequiredService<MemoryStore<ActivityExecutionRecord>>();
        backing.Save(Record("ae-own", "tenant-a"), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Record("ae-other", "tenant-b"), x => x.Id);

        using var scope = services.CreateScope();
        using var _ = PushNamedTenant(scope.ServiceProvider);
        var manager = scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>();

        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-own"));
        Assert.NotNull(backing.FindById("ae-star"));
        Assert.NotNull(backing.FindById("ae-other"));
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, memory instance DeleteAsync does not remove * or foreign rows")]
    public async Task MemoryInstanceStoreDeleteAsync_NamedTenantDoesNotDeleteAgnosticOrForeignRows()
    {
        await using var services = BuildHost();
        AssertEnabledWithoutTenantsFeature(services);
        var backing = services.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-own", "tenant-a"), x => x.Id);
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Instance("i-other", "tenant-b"), x => x.Id);

        using var scope = services.CreateScope();
        using var _ = PushNamedTenant(scope.ServiceProvider);
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

        var deleted = await store.DeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("i-own"));
        Assert.NotNull(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-other"));
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, memory activity DeleteManyAsync does not remove * or foreign rows")]
    public async Task MemoryActivityStoreDeleteManyAsync_NamedTenantDoesNotDeleteAgnosticOrForeignRows()
    {
        await using var services = BuildHost();
        AssertEnabledWithoutTenantsFeature(services);
        var backing = services.GetRequiredService<MemoryStore<ActivityExecutionRecord>>();
        backing.Save(Record("ae-own", "tenant-a"), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Record("ae-other", "tenant-b"), x => x.Id);

        using var scope = services.CreateScope();
        using var _ = PushNamedTenant(scope.ServiceProvider);
        var store = scope.ServiceProvider.GetRequiredService<IActivityExecutionStore>();

        var deleted = await store.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-own"));
        Assert.NotNull(backing.FindById("ae-star"));
        Assert.NotNull(backing.FindById("ae-other"));
    }

    private static ServiceProvider BuildHost()
    {
        var services = new ServiceCollection();
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.Configure<TenantsOptions>(options => options.IsEnabled = true);
        services.AddSingleton<ITenantsProvider>(_ => new FixedTenantsProvider("tenant-a", "tenant-b"));
        services.TryAddTenancyStatus();
        services.AddMemoryStore<WorkflowInstance, MemoryWorkflowInstanceStore>();
        services.AddScoped<IWorkflowInstanceStore>(sp => sp.GetRequiredService<MemoryWorkflowInstanceStore>());
        services.AddMemoryStore<ActivityExecutionRecord, MemoryActivityExecutionStore>();
        services.AddScoped<IActivityExecutionStore>(sp => sp.GetRequiredService<MemoryActivityExecutionStore>());
        services.AddScoped<IWorkflowInstanceManager, WorkflowInstanceManager>();
        services.AddScoped<IActivityExecutionManager, DefaultActivityExecutionManager>();
        services.AddSingleton(Substitute.For<IWorkflowInstanceFactory>());
        services.AddSingleton(Substitute.For<INotificationSender>());
        services.AddSingleton(new WorkflowStateMapper());
        services.AddSingleton(Substitute.For<IWorkflowStateExtractor>());
        services.AddSingleton(Substitute.For<IWorkflowStateSerializer>());
        return services.BuildServiceProvider();
    }

    private static void AssertEnabledWithoutTenantsFeature(IServiceProvider services)
    {
        Assert.True(services.GetRequiredService<ITenancyStatus>().IsEnabled);
        Assert.IsType<DefaultTenantAccessor>(services.GetRequiredService<ITenantAccessor>());
        Assert.NotNull(services.GetService<ITenantsProvider>());
    }

    private static IDisposable PushNamedTenant(IServiceProvider services) =>
        services.GetRequiredService<ITenantAccessor>().PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" });

    private static WorkflowInstance Instance(string id, string? tenantId) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            DefinitionId = "def",
            DefinitionVersionId = "def-v1",
            Version = 1
        };

    private static ActivityExecutionRecord Record(string id, string? tenantId) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            WorkflowInstanceId = "instance-1",
            ActivityId = id,
            ActivityNodeId = $"node-{id}",
            ActivityType = "Elsa.WriteLine",
            ActivityTypeVersion = 1,
            ActivityName = id,
            Status = ActivityStatus.Running,
            StartedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

    private sealed class FixedTenantsProvider(params string[] tenantIds) : ITenantsProvider
    {
        public Task<IEnumerable<Tenant>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(tenantIds.Select(id => new Tenant { Id = id, Name = id }));

        public async Task<Tenant?> FindAsync(TenantFilter filter, CancellationToken cancellationToken = default)
        {
            var tenants = await ListAsync(cancellationToken);
            return filter.Apply(tenants.AsQueryable()).FirstOrDefault();
        }
    }
}
