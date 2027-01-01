using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Mappers;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Management.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace Elsa.Workflows.Management.UnitTests.Services;

/// <summary>
/// Single-tenant hosts keep EF multitenancy off and still resolve
/// <see cref="DefaultTenantAccessor"/> from DI. Deletes must see and remove those host rows.
/// </summary>
public class WorkflowInstanceManagerTenancyOffDeleteTests
{
    [Fact(DisplayName = "With tenancy off, BulkDeleteAsync deletes empty, null, and * rows and leaves named rows hidden at find time")]
    public async Task BulkDeleteAsync_WhenTenancyOff_DeletesEmptyNullAndAgnosticRowsAndLeavesNamedHidden()
    {
        // Arrange
        await using var services = BuildServices();
        AssertTenancyOffAccessor(services);
        var backing = services.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-empty", ""), x => x.Id);
        backing.Save(Instance("i-null", null), x => x.Id);
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Instance("i-named", "tenant-a"), x => x.Id);
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

        var visible = (await store.SummarizeManyAsync(new WorkflowInstanceFilter())).Select(x => x.Id).Order().ToArray();
        Assert.Equal(["i-empty", "i-null", "i-star"], visible);

        // Act
        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        // Assert
        Assert.Equal(3, deleted);
        Assert.Empty(await store.FindManyAsync(new WorkflowInstanceFilter()));
        Assert.Null(backing.FindById("i-empty"));
        Assert.Null(backing.FindById("i-null"));
        Assert.Null(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-named"));
    }

    [Fact(DisplayName = "With tenancy off, DeleteAsync deletes an empty-tenant row matched by filter")]
    public async Task DeleteAsync_WhenTenancyOff_DeletesEmptyTenantRowMatchedByFilter()
    {
        // Arrange
        await using var services = BuildServices();
        AssertTenancyOffAccessor(services);
        var backing = services.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-keep", ""), x => x.Id);
        backing.Save(Instance("i-delete", ""), x => x.Id);
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

        Assert.NotNull(await store.FindAsync(new WorkflowInstanceFilter { Id = "i-delete" }));

        // Act
        var deleted = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-delete" });

        // Assert
        Assert.True(deleted);
        Assert.Null(backing.FindById("i-delete"));
        Assert.NotNull(backing.FindById("i-keep"));
    }

    [Fact(DisplayName = "With tenancy off, DeleteAsync deletes a * row matched by filter")]
    public async Task DeleteAsync_WhenTenancyOff_DeletesAgnosticRowMatchedByFilter()
    {
        // Arrange
        await using var services = BuildServices();
        AssertTenancyOffAccessor(services);
        var backing = services.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-keep", ""), x => x.Id);
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

        Assert.NotNull(await store.FindAsync(new WorkflowInstanceFilter { Id = "i-star" }));

        // Act
        var deleted = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-star" });

        // Assert
        Assert.True(deleted);
        Assert.Null(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-keep"));
    }

    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.AddSingleton<ITenancyStatus>(_ => new DisabledTenancyStatus());
        services.AddMemoryStore<WorkflowInstance, MemoryWorkflowInstanceStore>();
        services.AddScoped<IWorkflowInstanceStore>(sp => sp.GetRequiredService<MemoryWorkflowInstanceStore>());
        services.AddScoped<IWorkflowInstanceManager, WorkflowInstanceManager>();
        services.AddSingleton(Substitute.For<IWorkflowInstanceFactory>());
        services.AddSingleton(Substitute.For<INotificationSender>());
        services.AddSingleton(new WorkflowStateMapper());
        services.AddSingleton(Substitute.For<IWorkflowStateExtractor>());
        services.AddSingleton(Substitute.For<IWorkflowStateSerializer>());
        return services.BuildServiceProvider();
    }

    private static void AssertTenancyOffAccessor(IServiceProvider services)
    {
        var accessor = services.GetRequiredService<ITenantAccessor>();
        Assert.IsType<DefaultTenantAccessor>(accessor);
        Assert.Null(accessor.Tenant);
        Assert.Equal(Tenant.DefaultTenantId, accessor.TenantId);
        Assert.False(services.GetRequiredService<ITenancyStatus>().IsEnabled);
        using var scope = services.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>());
    }

    private sealed class DisabledTenancyStatus : ITenancyStatus
    {
        public bool IsEnabled => false;
    }

    private static WorkflowInstance Instance(string id, string? tenantId) =>
        new()
        {
            Id = id,
            TenantId = tenantId,
            DefinitionId = "def",
            DefinitionVersionId = "def-v1",
            Version = 1
        };
}
