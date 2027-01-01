using Elsa.Common;
using Elsa.Common.Codecs;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Mediator.Contracts;
using Elsa.Persistence.EFCore.EntityHandlers;
using Elsa.Persistence.EFCore.Extensions;
using Elsa.Persistence.EFCore.Modules.Management;
using Elsa.Persistence.EFCore.Modules.Runtime;
using Elsa.Features.Services;
using Elsa.Persistence.EFCore.Sqlite;
using Elsa.Tenants.Extensions;
using Elsa.Tenants.Options;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Contracts;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Mappers;
using Elsa.Workflows.Management.Options;
using Elsa.Workflows.Management.Services;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using ModuleTenantsFeature = Elsa.Tenants.Features.TenantsFeature;
using ShellTenantsFeature = Elsa.Tenants.ShellFeatures.TenantsFeature;

namespace Elsa.Persistence.EFCore.UnitTests;

/// <summary>
/// EF with <see cref="TenantsOptions.IsEnabled"/> false is the normal single-tenant host.
/// <see cref="DefaultTenantAccessor"/> still comes from DI; deletes must see and remove host rows.
/// </summary>
public class OwnedDeletesOnSingleTenantHostsEfTests
{
    [Fact(DisplayName = "With EF tenancy off, BulkDeleteAsync deletes empty, null, *, and leftover named-tenant instances")]
    public async Task BulkDeleteAsync_WhenTenancyOff_DeletesEmptyNullAgnosticAndNamedRows()
    {
        await using var harness = await EfHarness.CreateAsync();

        // Arrange
        harness.AssertTenancyOffAccessor();
        await harness.SeedInstanceAsync("i-empty", "");
        await harness.SeedInstanceAsync("i-null", null);
        await harness.SeedInstanceAsync("i-star", Tenant.AgnosticTenantId);
        await harness.SeedInstanceAsync("i-named", "tenant-a");
        using var scope = harness.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

        var visible = (await store.SummarizeManyAsync(new WorkflowInstanceFilter())).Select(x => x.Id).Order().ToArray();
        Assert.Equal(["i-empty", "i-named", "i-null", "i-star"], visible);

        // Act
        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        // Assert
        Assert.Equal(4, deleted);
        Assert.Empty(await store.FindManyAsync(new WorkflowInstanceFilter()));
        Assert.Empty(await harness.ListInstanceIdsIgnoringFiltersAsync());
    }

    [Fact(DisplayName = "With EF tenancy off, DeleteAsync deletes an empty-tenant instance matched by filter")]
    public async Task DeleteAsync_WhenTenancyOff_DeletesEmptyTenantRowMatchedByFilter()
    {
        await using var harness = await EfHarness.CreateAsync();

        // Arrange
        harness.AssertTenancyOffAccessor();
        await harness.SeedInstanceAsync("i-keep", "");
        await harness.SeedInstanceAsync("i-delete", "");
        using var scope = harness.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();
        var store = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceStore>();

        Assert.NotNull(await store.FindAsync(new WorkflowInstanceFilter { Id = "i-delete" }));

        // Act
        var deleted = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-delete" });

        // Assert
        Assert.True(deleted);
        Assert.Equal(["i-keep"], await harness.ListInstanceIdsIgnoringFiltersAsync());
    }

    [Fact(DisplayName = "With EF tenancy off, DeleteAsync deletes a * instance and a leftover named-tenant instance")]
    public async Task DeleteAsync_WhenTenancyOff_DeletesAgnosticAndNamedRowsMatchedByFilter()
    {
        await using var harness = await EfHarness.CreateAsync();

        // Arrange
        harness.AssertTenancyOffAccessor();
        await harness.SeedInstanceAsync("i-star", Tenant.AgnosticTenantId);
        await harness.SeedInstanceAsync("i-named", "tenant-a");
        using var scope = harness.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

        // Act
        var deletedStar = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-star" });
        var deletedNamed = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-named" });

        // Assert
        Assert.True(deletedStar);
        Assert.True(deletedNamed);
        Assert.Empty(await harness.ListInstanceIdsIgnoringFiltersAsync());
    }

    [Fact(DisplayName = "With EF tenancy off, DeleteManyAsync deletes empty, null, *, and leftover named-tenant activity records")]
    public async Task DeleteManyAsync_WhenTenancyOff_DeletesEmptyNullAgnosticAndNamedActivityRows()
    {
        await using var harness = await EfHarness.CreateAsync();

        // Arrange
        harness.AssertTenancyOffAccessor();
        await harness.SeedActivityAsync("ae-empty", "");
        await harness.SeedActivityAsync("ae-null", null);
        await harness.SeedActivityAsync("ae-star", Tenant.AgnosticTenantId);
        await harness.SeedActivityAsync("ae-named", "tenant-a");
        using var scope = harness.Services.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>();
        var store = scope.ServiceProvider.GetRequiredService<IActivityExecutionStore>();

        var visible = (await store.FindManyAsync(new ActivityExecutionRecordFilter())).Select(x => x.Id).Order().ToArray();
        Assert.Equal(["ae-empty", "ae-named", "ae-null", "ae-star"], visible);

        // Act
        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        // Assert
        Assert.Equal(4, deleted);
        Assert.Empty(await store.FindManyAsync(new ActivityExecutionRecordFilter()));
        Assert.Empty(await harness.ListActivityIdsIgnoringFiltersAsync());
    }

    [Theory(DisplayName = "With TenantsFeature, a named tenant cannot BulkDelete * or another tenant's instances")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BulkDeleteAsync_WhenTenancyOn_NamedTenantDoesNotDeleteAgnosticOrForeignRows(bool useShellTenantsFeature)
    {
        await using var harness = await EfHarness.CreateAsync(tenancyEnabled: true, useShellTenantsFeature);

        // Arrange
        Assert.True(harness.Services.GetRequiredService<ITenancyStatus>().IsEnabled);
        await harness.SeedInstanceAsync("i-own", "tenant-a");
        await harness.SeedInstanceAsync("i-star", Tenant.AgnosticTenantId);
        await harness.SeedInstanceAsync("i-other", "tenant-b");
        using var scope = harness.Services.CreateScope();
        var accessor = scope.ServiceProvider.GetRequiredService<ITenantAccessor>();
        using var _ = accessor.PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" });
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

        // Act
        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        // Assert
        Assert.Equal(1, deleted);
        Assert.Equal(["i-other", "i-star"], await harness.ListInstanceIdsIgnoringFiltersAsync());
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot BulkDelete * or another tenant's instances")]
    public async Task BulkDeleteAsync_WhenIsEnabledWithoutTenantsFeature_NamedTenantDoesNotDeleteAgnosticOrForeignRows()
    {
        await using var harness = await EfHarness.CreateAsync(tenancyEnabled: true, registerTenantsFeature: false);

        Assert.True(harness.Services.GetRequiredService<ITenancyStatus>().IsEnabled);
        Assert.NotNull(harness.Services.GetService<ITenantsProvider>());
        await harness.SeedInstanceAsync("i-own", "tenant-a");
        await harness.SeedInstanceAsync("i-star", Tenant.AgnosticTenantId);
        await harness.SeedInstanceAsync("i-other", "tenant-b");
        using var scope = harness.Services.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantAccessor>().PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" });
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

        var deleted = await manager.BulkDeleteAsync(new WorkflowInstanceFilter());

        Assert.Equal(1, deleted);
        Assert.Equal(["i-other", "i-star"], await harness.ListInstanceIdsIgnoringFiltersAsync());
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot Delete * or another tenant's instance")]
    public async Task DeleteAsync_WhenIsEnabledWithoutTenantsFeature_NamedTenantDoesNotDeleteAgnosticOrForeignRows()
    {
        await using var harness = await EfHarness.CreateAsync(tenancyEnabled: true, registerTenantsFeature: false);

        await harness.SeedInstanceAsync("i-star", Tenant.AgnosticTenantId);
        await harness.SeedInstanceAsync("i-other", "tenant-b");
        using var scope = harness.Services.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantAccessor>().PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" });
        var manager = scope.ServiceProvider.GetRequiredService<IWorkflowInstanceManager>();

        var deletedStar = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-star" });
        var deletedOther = await manager.DeleteAsync(new WorkflowInstanceFilter { Id = "i-other" });

        Assert.False(deletedStar);
        Assert.False(deletedOther);
        Assert.Equal(["i-other", "i-star"], await harness.ListInstanceIdsIgnoringFiltersAsync());
    }

    [Fact(DisplayName = "With IsEnabled true and no TenantsFeature, a named tenant cannot DeleteMany activity * or foreign rows")]
    public async Task DeleteManyAsync_WhenIsEnabledWithoutTenantsFeature_NamedTenantDoesNotDeleteAgnosticOrForeignActivityRows()
    {
        await using var harness = await EfHarness.CreateAsync(tenancyEnabled: true, registerTenantsFeature: false);

        await harness.SeedActivityAsync("ae-own", "tenant-a");
        await harness.SeedActivityAsync("ae-star", Tenant.AgnosticTenantId);
        await harness.SeedActivityAsync("ae-other", "tenant-b");
        using var scope = harness.Services.CreateScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantAccessor>().PushContext(new Tenant { Id = "tenant-a", Name = "tenant-a" });
        var manager = scope.ServiceProvider.GetRequiredService<IActivityExecutionManager>();

        var deleted = await manager.DeleteManyAsync(new ActivityExecutionRecordFilter());

        Assert.Equal(1, deleted);
        Assert.Equal(["ae-other", "ae-star"], await harness.ListActivityIdsIgnoringFiltersAsync());
    }

    private sealed class EfHarness : IAsyncDisposable
    {
        private readonly string _managementPath;
        private readonly string _runtimePath;
        private readonly bool _tenancyEnabled;

        private EfHarness(string managementPath, string runtimePath, bool tenancyEnabled, ServiceProvider services)
        {
            _managementPath = managementPath;
            _runtimePath = runtimePath;
            _tenancyEnabled = tenancyEnabled;
            Services = services;
        }

        public ServiceProvider Services { get; }

        public static async Task<EfHarness> CreateAsync(bool tenancyEnabled = false, bool useShellTenantsFeature = false, bool registerTenantsFeature = true)
        {
            var managementPath = Path.Join(Path.GetTempPath(), $"elsa-tenancy-off-mgmt-{Guid.NewGuid():N}.db");
            var runtimePath = Path.Join(Path.GetTempPath(), $"elsa-tenancy-off-rt-{Guid.NewGuid():N}.db");
            var migrationsAssembly = typeof(ManagementDbContextFactory).Assembly;

            var services = new ServiceCollection();
            services.AddLogging();
            services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
            if (tenancyEnabled)
            {
                if (registerTenantsFeature)
                {
                    RegisterTenantsFeature(services, useShellTenantsFeature);
                }
                else
                {
                    services.Configure<TenantsOptions>(options => options.IsEnabled = true);
                    services.AddSingleton<ITenantsProvider>(_ => new FixedTenantsProvider("tenant-a", "tenant-b"));
                    services.TryAddTenancyStatus();
                }
            }
            else
            {
                services.Configure<TenantsOptions>(options => options.IsEnabled = false);
                services.TryAddTenancyStatus();
            }
            services.AddScoped<IEntitySavingHandler, ApplyTenantId>();
            services.AddScoped<IEntityModelCreatingHandler, SetTenantIdFilter>();
            services.AddSqliteEntityModelCreatingHandlers();
            services.AddDbContextFactory<ManagementElsaDbContext>((_, builder) =>
            {
                builder.UseElsaSqlite(migrationsAssembly, $"Data Source={managementPath};Default Timeout=30");
                if (tenancyEnabled)
                {
                    builder.ReplaceService<IModelCacheKeyFactory, TenancyOnModelCacheKeyFactory>();
                }
                else
                {
                    builder.ReplaceService<IModelCacheKeyFactory, TenancyOffModelCacheKeyFactory>();
                }
            });
            services.AddDbContextFactory<RuntimeElsaDbContext>((_, builder) =>
            {
                builder.UseElsaSqlite(migrationsAssembly, $"Data Source={runtimePath};Default Timeout=30");
                if (tenancyEnabled)
                {
                    builder.ReplaceService<IModelCacheKeyFactory, TenancyOnModelCacheKeyFactory>();
                }
                else
                {
                    builder.ReplaceService<IModelCacheKeyFactory, TenancyOffModelCacheKeyFactory>();
                }
            });
            services.Decorate<IDbContextFactory<ManagementElsaDbContext>, TenantAwareDbContextFactory<ManagementElsaDbContext>>();
            services.Decorate<IDbContextFactory<RuntimeElsaDbContext>, TenantAwareDbContextFactory<RuntimeElsaDbContext>>();
            services.AddScoped<EntityStore<ManagementElsaDbContext, WorkflowInstance>>();
            services.AddScoped<EntityStore<RuntimeElsaDbContext, ActivityExecutionRecord>>();
            services.AddSingleton(Substitute.For<IWorkflowStateSerializer>());
            services.AddSingleton<ICompressionCodecResolver>(_ => new CompressionCodecResolver([new None()]));
            services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new ManagementOptions()));
            services.AddSingleton(Substitute.For<IPayloadSerializer>());
            services.AddScoped<IWorkflowInstanceStore, EFCoreWorkflowInstanceStore>();
            services.AddScoped<IActivityExecutionStore, EFCoreActivityExecutionStore>();
            services.AddScoped<IWorkflowInstanceManager, WorkflowInstanceManager>();
            services.AddScoped<IActivityExecutionManager, DefaultActivityExecutionManager>();
            services.AddSingleton(Substitute.For<IWorkflowInstanceFactory>());
            services.AddSingleton(Substitute.For<INotificationSender>());
            services.AddSingleton(new WorkflowStateMapper());
            services.AddSingleton(Substitute.For<IWorkflowStateExtractor>());
            var provider = services.BuildServiceProvider();

            await using (var management = await provider.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync())
            {
                await management.Database.EnsureCreatedAsync();
            }
            await using (var runtime = await provider.GetRequiredService<IDbContextFactory<RuntimeElsaDbContext>>().CreateDbContextAsync())
            {
                await runtime.Database.EnsureCreatedAsync();
            }

            return new(managementPath, runtimePath, tenancyEnabled, provider);
        }

        public void AssertTenancyOffAccessor()
        {
            var accessor = Services.GetRequiredService<ITenantAccessor>();
            Assert.IsType<DefaultTenantAccessor>(accessor);
            Assert.Null(accessor.Tenant);
            Assert.Equal(Tenant.DefaultTenantId, accessor.TenantId);
            Assert.False(Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TenantsOptions>>().Value.IsEnabled);
            Assert.False(Services.GetRequiredService<ITenancyStatus>().IsEnabled);
        }

        private static void RegisterTenantsFeature(IServiceCollection services, bool useShellTenantsFeature)
        {
            if (useShellTenantsFeature)
            {
                new ShellTenantsFeature().ConfigureServices(services);
                return;
            }

            var module = Substitute.For<IModule>();
            module.Services.Returns(services);
            new ModuleTenantsFeature(module).Apply();
        }

        public async Task SeedInstanceAsync(string id, string? tenantId)
        {
            await using var dbContext = await Services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync();
            dbContext.WorkflowInstances.Add(new()
            {
                Id = id,
                DefinitionId = "def",
                DefinitionVersionId = "def-v1",
                Version = 1,
                TenantId = tenantId,
                CreatedAt = DateTimeOffset.UnixEpoch,
                UpdatedAt = DateTimeOffset.UnixEpoch
            });

            if (_tenancyEnabled && tenantId == Tenant.AgnosticTenantId)
            {
                using var grant = SharedTenantWriteScope.Enter<WorkflowInstance>();
                await dbContext.SaveChangesAsync();
                return;
            }

            await dbContext.SaveChangesAsync();
        }

        public async Task SeedActivityAsync(string id, string? tenantId)
        {
            await using var dbContext = await Services.GetRequiredService<IDbContextFactory<RuntimeElsaDbContext>>().CreateDbContextAsync();
            dbContext.ActivityExecutionRecords.Add(new()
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
                StartedAt = DateTimeOffset.UnixEpoch
            });

            if (_tenancyEnabled && tenantId == Tenant.AgnosticTenantId)
            {
                using var grant = SharedTenantWriteScope.Enter<ActivityExecutionRecord>();
                await dbContext.SaveChangesAsync();
                return;
            }

            await dbContext.SaveChangesAsync();
        }

        public async Task<List<string>> ListInstanceIdsIgnoringFiltersAsync()
        {
            await using var dbContext = await Services.GetRequiredService<IDbContextFactory<ManagementElsaDbContext>>().CreateDbContextAsync();
            return await dbContext.WorkflowInstances.IgnoreQueryFilters().Select(x => x.Id).OrderBy(x => x).ToListAsync();
        }

        public async Task<List<string>> ListActivityIdsIgnoringFiltersAsync()
        {
            await using var dbContext = await Services.GetRequiredService<IDbContextFactory<RuntimeElsaDbContext>>().CreateDbContextAsync();
            return await dbContext.ActivityExecutionRecords.IgnoreQueryFilters().Select(x => x.Id).OrderBy(x => x).ToListAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync();
            SqliteConnection.ClearAllPools();
            File.Delete(_managementPath);
            File.Delete(_runtimePath);
        }
    }

    /// <summary>
    /// Keeps this tenancy-off model from sharing a cache entry with tenancy-on tests in the same process.
    /// </summary>
    private sealed class TenancyOffModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), designTime, "tenancy-off-owned-deletes");
    }

    private sealed class TenancyOnModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), designTime, "tenancy-on-owned-deletes");
    }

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
