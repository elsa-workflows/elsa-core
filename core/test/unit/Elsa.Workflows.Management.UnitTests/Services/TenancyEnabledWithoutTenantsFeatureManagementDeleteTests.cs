using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Features.Services;
using Elsa.Mediator.Contracts;
using Elsa.Tenants.Extensions;
using Elsa.Tenants.Options;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Features;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using ModuleManagementFeature = Elsa.Workflows.Management.Features.WorkflowManagementFeature;
using ShellManagementFeature = Elsa.Workflows.Management.ShellFeatures.WorkflowManagementFeature;
using ModuleWorkflowInstancesFeature = Elsa.Workflows.Management.Features.WorkflowInstancesFeature;
using ShellWorkflowInstancesFeature = Elsa.Workflows.Management.ShellFeatures.WorkflowInstancesFeature;

namespace Elsa.Workflows.Management.UnitTests.Services;

/// <summary>
/// A management-only host can set <c>TenantsOptions.IsEnabled</c> without TenantsFeature or the workflow runtime.
/// Ownership must still follow that flag.
/// </summary>
public class TenancyEnabledWithoutTenantsFeatureManagementDeleteTests
{
    [Theory(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot BulkDelete * or another tenant's instances on a management-only host")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagementFeature_WhenIsEnabledWithoutTenantsFeature_NamedTenantCannotDeleteAgnosticOrForeignRows(bool useShell)
    {
        // Arrange
        var services = new ServiceCollection();
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.Configure<TenantsOptions>(options => options.IsEnabled = true);
        services.TryAddTenancyStatus();
        ApplyManagementFeatureOnly(services, useShell);
        services.AddSingleton(Substitute.For<IWorkflowInstanceFactory>());
        services.AddSingleton(Substitute.For<INotificationSender>());
        services.AddSingleton(Substitute.For<IWorkflowStateExtractor>());
        services.AddSingleton(Substitute.For<IWorkflowStateSerializer>());
        await using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<ITenancyStatus>().IsEnabled);

        var backing = provider.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-own", "tenant-a"), x => x.Id);
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Instance("i-other", "tenant-b"), x => x.Id);

        using (var scope = provider.CreateScope())
        {
            var accessor = scope.ServiceProvider.GetRequiredService<ITenantAccessor>();
            using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            {
                var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

                // Act
                var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

                // Assert
                Assert.Equal(1, deleted);
            }
        }

        Assert.Null(backing.FindById("i-own"));
        Assert.NotNull(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-other"));
    }

    [Theory(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot Delete * or another tenant's instances from WorkflowInstancesFeature")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkflowInstancesFeature_WhenIsEnabledWithoutManagementOrTenantsFeature_NamedTenantCannotDeleteAgnosticOrForeignRows(bool useShell)
    {
        // Arrange
        var services = new ServiceCollection();
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.Configure<TenantsOptions>(options => options.IsEnabled = true);
        services.TryAddTenancyStatus();
        ApplyWorkflowInstancesFeatureOnly(services, useShell);
        await using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<ITenancyStatus>().IsEnabled);

        var backing = provider.GetRequiredService<MemoryStore<WorkflowInstance>>();
        backing.Save(Instance("i-own", "tenant-a"), x => x.Id);
        backing.Save(Instance("i-star", Tenant.AgnosticTenantId), x => x.Id);
        backing.Save(Instance("i-other", "tenant-b"), x => x.Id);

        using (var scope = provider.CreateScope())
        {
            var accessor = scope.ServiceProvider.GetRequiredService<ITenantAccessor>();
            using (accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" }))
            {
                var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

                // Act
                var deleted = await store.DeleteAsync(new WorkflowInstanceFilter());

                // Assert
                Assert.Equal(1, deleted);
            }
        }

        Assert.Null(backing.FindById("i-own"));
        Assert.NotNull(backing.FindById("i-star"));
        Assert.NotNull(backing.FindById("i-other"));
    }

    private static void ApplyManagementFeatureOnly(IServiceCollection services, bool useShell)
    {
        if (useShell)
        {
            new ShellManagementFeature().ConfigureServices(services);
        }
        else
        {
            var module = Substitute.For<IModule>();
            module.Services.Returns(services);
            new ModuleManagementFeature(module).Apply();
            services.AddScoped<IWorkflowInstanceStore>(sp => sp.GetRequiredService<MemoryWorkflowInstanceStore>());
        }
    }

    private static void ApplyWorkflowInstancesFeatureOnly(IServiceCollection services, bool useShell)
    {
        if (useShell)
        {
            new ShellWorkflowInstancesFeature().ConfigureServices(services);
        }
        else
        {
            var module = Substitute.For<IModule>();
            module.Services.Returns(services);
            new ModuleWorkflowInstancesFeature(module).Apply();
            services.TryAddScoped<MemoryWorkflowInstanceStore>();
        }

        services.TryAddSingleton<MemoryStore<WorkflowInstance>>();
    }

    private static WorkflowInstance Instance(string id, string? tenantId)
    {
        return new()
        {
            Id = id,
            TenantId = tenantId,
            DefinitionId = "def",
            DefinitionVersionId = "def-v1",
            Version = 1
        };
    }
}
