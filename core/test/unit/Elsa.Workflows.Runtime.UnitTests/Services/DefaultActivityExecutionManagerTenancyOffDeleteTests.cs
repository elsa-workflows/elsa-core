using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Extensions;
using Elsa.Mediator.Contracts;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace Elsa.Workflows.Runtime.UnitTests.Services;

/// <summary>
/// Single-tenant hosts keep EF multitenancy off and still resolve
/// <see cref="DefaultTenantAccessor"/> from DI. Deletes must see and remove those host rows.
/// </summary>
public class DefaultActivityExecutionManagerTenancyOffDeleteTests
{
    [Fact(DisplayName = "With tenancy off, DeleteManyAsync deletes empty, null, and * rows and leaves named rows hidden at find time")]
    public async Task DeleteManyAsync_WhenTenancyOff_DeletesEmptyNullAndAgnosticRowsAndLeavesNamedHidden()
    {
        // Arrange
        await using var services = BuildServices();
        AssertTenancyOffAccessor(services);
        var backing = services.GetRequiredService<MemoryStore<ActivityExecutionRecord>>();
        backing.Save(Record("ae-empty", ""), x => x.Id);
        backing.Save(Record("ae-null", null), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Record("ae-named", "tenant-a"), x => x.Id);
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>();
        var store = scope.ServiceProvider.GetRequiredService<IActivityExecutionStore>();

        var visible = (await store.FindManyAsync(new ActivityExecutionRecordFilter())).Select(x => x.Id).Order().ToArray();
        Assert.Equal(["ae-empty", "ae-null", "ae-star"], visible);

        // Act
        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        // Assert
        Assert.Equal(3, deleted);
        Assert.Empty(await store.FindManyAsync(new ActivityExecutionRecordFilter()));
        Assert.Null(backing.FindById("ae-empty"));
        Assert.Null(backing.FindById("ae-null"));
        Assert.Null(backing.FindById("ae-star"));
        Assert.NotNull(backing.FindById("ae-named"));
    }

    [Fact(DisplayName = "With tenancy off, DeleteManyAsync deletes only the empty-tenant rows matched by filter")]
    public async Task DeleteManyAsync_WhenTenancyOff_DeletesEmptyTenantRowsMatchedByFilter()
    {
        // Arrange
        await using var services = BuildServices();
        AssertTenancyOffAccessor(services);
        var backing = services.GetRequiredService<MemoryStore<ActivityExecutionRecord>>();
        backing.Save(Record("ae-keep", ""), x => x.Id);
        backing.Save(Record("ae-delete", ""), x => x.Id);
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>();

        // Act
        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter { Id = "ae-delete" });

        // Assert
        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-delete"));
        Assert.NotNull(backing.FindById("ae-keep"));
    }

    [Fact(DisplayName = "With tenancy off, DeleteManyAsync deletes a * row matched by filter")]
    public async Task DeleteManyAsync_WhenTenancyOff_DeletesAgnosticRowMatchedByFilter()
    {
        // Arrange
        await using var services = BuildServices();
        AssertTenancyOffAccessor(services);
        var backing = services.GetRequiredService<MemoryStore<ActivityExecutionRecord>>();
        backing.Save(Record("ae-keep", ""), x => x.Id);
        backing.Save(Record("ae-star", Tenant.AgnosticTenantId), x => x.Id);
        using var scope = services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>();

        // Act
        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter { Id = "ae-star" });

        // Assert
        Assert.Equal(1, deleted);
        Assert.Null(backing.FindById("ae-star"));
        Assert.NotNull(backing.FindById("ae-keep"));
    }

    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.AddSingleton<ITenancyStatus>(_ => new DisabledTenancyStatus());
        services.AddMemoryStore<ActivityExecutionRecord, MemoryActivityExecutionStore>();
        services.AddScoped<IActivityExecutionStore>(sp => sp.GetRequiredService<MemoryActivityExecutionStore>());
        services.AddScoped<IActivityExecutionManager, DefaultActivityExecutionManager>();
        services.AddSingleton(Substitute.For<INotificationSender>());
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
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>());
    }

    private sealed class DisabledTenancyStatus : ITenancyStatus
    {
        public bool IsEnabled => false;
    }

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
}
