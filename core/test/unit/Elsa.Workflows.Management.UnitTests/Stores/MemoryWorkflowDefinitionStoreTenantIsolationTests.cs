using Elsa.Common.Models;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Tenants.Extensions;
using Elsa.Tenants.Options;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Exceptions;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Management.Models;
using Elsa.Workflows.Management.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Management.UnitTests.Stores;

/// <summary>
/// Memory must honor ambient tenant + <see cref="WorkflowDefinitionFilter.TenantAgnostic"/>
/// the same way EF does via <c>SetTenantIdFilter</c> / <c>IgnoreQueryFilters</c>.
/// </summary>
public class MemoryWorkflowDefinitionStoreTenantIsolationTests
{
    [Fact(DisplayName = "FindManyAsync hides other tenants and keeps * visible")]
    public async Task FindManyAsync_WhenNotTenantAgnostic_HidesOtherTenants()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var found = (await store.FindManyAsync(new WorkflowDefinitionFilter())).ToList();

        Assert.Equal(2, found.Count);
        Assert.Contains(found, x => x.Id == "def-a");
        Assert.Contains(found, x => x.Id == "def-star");
        Assert.DoesNotContain(found, x => x.Id == "def-b");
    }

    [Fact(DisplayName = "FindManyAsync with TenantAgnostic returns every tenant")]
    public async Task FindManyAsync_WhenTenantAgnostic_ReturnsAllTenants()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var found = (await store.FindManyAsync(new WorkflowDefinitionFilter { TenantAgnostic = true })).ToList();

        Assert.Equal(3, found.Count);
        Assert.Contains(found, x => x.Id == "def-a");
        Assert.Contains(found, x => x.Id == "def-b");
        Assert.Contains(found, x => x.Id == "def-star");
    }

    [Fact(DisplayName = "FindAsync does not return another tenant's row by Id")]
    public async Task FindAsync_WhenOtherTenant_ReturnsNull()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var found = await store.FindAsync(new WorkflowDefinitionFilter { Id = "def-b" });

        Assert.Null(found);
    }

    [Fact(DisplayName = "AnyAsync is false when only another tenant matches")]
    public async Task AnyAsync_WhenOnlyOtherTenantMatches_ReturnsFalse()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var exists = await store.AnyAsync(new WorkflowDefinitionFilter { Id = "def-b" });

        Assert.False(exists);
    }

    [Fact(DisplayName = "AnyAsync with TenantAgnostic finds a version id owned by another tenant")]
    public async Task AnyAsync_WhenTenantAgnostic_FindsOtherTenantId()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var exists = await store.AnyAsync(new WorkflowDefinitionFilter { Id = "def-b", TenantAgnostic = true });

        Assert.True(exists);
    }

    [Fact(DisplayName = "CountDistinctAsync counts only the current tenant's definition IDs")]
    public async Task CountDistinctAsync_CountsOnlyVisibleDefinitions()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var count = await store.CountDistinctAsync();

        Assert.Equal(2, count);
    }

    [Fact(DisplayName = "GetIsNameUnique allows the same name in another tenant")]
    public async Task GetIsNameUnique_AllowsSameNameInAnotherTenant()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("def-b", "order", "tenant-b"));

        var unique = await store.GetIsNameUnique("order");

        Assert.True(unique);
    }

    [Fact(DisplayName = "GetIsNameUnique is false when the current tenant already has the name")]
    public async Task GetIsNameUnique_WhenCurrentTenantOwnsTheName_ReturnsFalse()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Definition("def-a", "order", "tenant-a"));

        var unique = await store.GetIsNameUnique("order");

        Assert.False(unique);
    }

    [Fact(DisplayName = "DeleteAsync does not remove another tenant's rows")]
    public async Task DeleteAsync_DoesNotDeleteOtherTenantRows()
    {
        var store = CreateStore("tenant-a");
        await SeedMixedTenantsAsync(store);

        var deleted = await store.DeleteAsync(new WorkflowDefinitionFilter());
        var remaining = (await store.FindManyAsync(new WorkflowDefinitionFilter { TenantAgnostic = true })).ToList();

        Assert.Equal(2, deleted);
        Assert.Single(remaining);
        Assert.Equal("def-b", remaining[0].Id);
    }

    [Fact(DisplayName = "DeleteAsync with a shared DefinitionId leaves the other tenant's versions")]
    public async Task DeleteAsync_WhenDefinitionIdIsShared_LeavesOtherTenantRows()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Definition("def-a", "Order", "tenant-a", definitionId: "order"));
        await tenantB.SaveAsync(Definition("def-b", "Order", "tenant-b", definitionId: "order"));

        var deleted = await tenantA.DeleteAsync(new WorkflowDefinitionFilter { DefinitionId = "order" });
        var remainingForA = (await tenantA.FindManyAsync(new WorkflowDefinitionFilter { DefinitionId = "order" })).ToList();
        var remainingForB = (await tenantB.FindManyAsync(new WorkflowDefinitionFilter { DefinitionId = "order" })).ToList();

        Assert.Equal(1, deleted);
        Assert.Empty(remainingForA);
        Assert.Single(remainingForB);
        Assert.Equal("def-b", remainingForB[0].Id);
    }

    [Fact(DisplayName = "FindManyAsync on the default tenant includes null TenantId rows")]
    public async Task FindManyAsync_WhenAmbientIsDefault_IncludesNullTenantId()
    {
        var store = CreateStore(Tenant.DefaultTenantId);
        await store.SaveAsync(Definition("def-null", "Null", tenantId: null));
        await store.SaveAsync(Definition("def-a", "A", "tenant-a"));

        var found = (await store.FindManyAsync(new WorkflowDefinitionFilter())).ToList();

        Assert.Single(found);
        Assert.Equal("def-null", found[0].Id);
    }

    [Fact(DisplayName = "FindManyAsync on a named tenant hides null TenantId rows")]
    public async Task FindManyAsync_WhenAmbientIsNamed_HidesNullTenantId()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        backing.Save(Definition("def-null", "Null", tenantId: null), x => x.Id);
        var store = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        await store.SaveAsync(Definition("def-a", "A", "tenant-a"));

        var found = (await store.FindManyAsync(new WorkflowDefinitionFilter())).ToList();

        Assert.Single(found);
        Assert.Equal("def-a", found[0].Id);
    }

    [Fact(DisplayName = "SaveAsync by another tenant leaves the owning tenant's row untouched")]
    public async Task SaveAsync_WhenOtherTenantOwnsId_ThrowsAndLeavesRowUntouched()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Definition("def-a", "Original", "tenant-a", definitionId: "order"));

        var attempt = Definition("def-a", "Stolen", "tenant-b", definitionId: "hijacked");
        await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() => tenantB.SaveAsync(attempt));

        var remaining = backing.FindById("def-a");
        Assert.NotNull(remaining);
        Assert.Equal("tenant-a", remaining.TenantId);
        Assert.Equal("Original", remaining.Name);
        Assert.Equal("order", remaining.DefinitionId);
    }

    [Fact(DisplayName = "SaveAsync requires SharedTenantWriteScope before overwriting a * row")]
    public async Task SaveAsync_WhenAgnosticRow_NamedTenantThrowsAndScopePreservesStar()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var host = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantB = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-b"));
        await host.SaveAsync(Definition("def-star", "Star", Tenant.AgnosticTenantId, definitionId: "shared"));

        await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() =>
            tenantB.SaveAsync(Definition("def-star", "Overwritten", null, definitionId: "shared")));

        var intact = backing.FindById("def-star");
        Assert.NotNull(intact);
        Assert.Equal(Tenant.AgnosticTenantId, intact.TenantId);
        Assert.Equal("Star", intact.Name);

        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
            await tenantB.SaveAsync(Definition("def-star", "UpdatedStar", null, definitionId: "shared"));

        var updated = backing.FindById("def-star");
        Assert.NotNull(updated);
        Assert.Equal(Tenant.AgnosticTenantId, updated.TenantId);
        Assert.Equal("UpdatedStar", updated.Name);
    }

    [Fact(DisplayName = "SaveAsync stamps a missing TenantId with the ambient tenant when tenancy is enabled")]
    public async Task SaveAsync_WhenTenantIdIsNull_StampsAmbientTenant()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var store = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        var definition = Definition("def-new", "Stamped", tenantId: null);

        await store.SaveAsync(definition);

        Assert.Equal("tenant-a", definition.TenantId);
        Assert.Equal("tenant-a", backing.FindById("def-new")?.TenantId);
    }

    [Fact(DisplayName = "SaveAsync leaves tenancy-off saves unaffected")]
    public async Task SaveAsync_WhenTenancyIsOff_AllowsOverwriteAndKeepsNullTenantId()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        backing.Save(Definition("def-a", "Original", "tenant-a", definitionId: "order"), x => x.Id);
        var store = new MemoryWorkflowDefinitionStore(backing);

        var updated = Definition("def-a", "Updated", tenantId: null, definitionId: "order");
        await store.SaveAsync(updated);

        var stored = backing.FindById("def-a");
        Assert.NotNull(stored);
        Assert.Null(stored.TenantId);
        Assert.Equal("Updated", stored.Name);
    }

    [Fact(DisplayName = "SaveManyAsync rejects a batch containing another tenant's Id without partial writes")]
    public async Task SaveManyAsync_WhenMixedBatchContainsForeignId_ThrowsWithoutPartialWrites()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Definition("def-a", "Original", "tenant-a", definitionId: "order-a"));

        await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() =>
            tenantB.SaveManyAsync([
                Definition("def-b-new", "ShouldNotLand", "tenant-b", definitionId: "order-b"),
                Definition("def-a", "Stolen", "tenant-b", definitionId: "order-a")
            ]));

        Assert.Null(backing.FindById("def-b-new"));
        var intact = backing.FindById("def-a");
        Assert.NotNull(intact);
        Assert.Equal("tenant-a", intact.TenantId);
        Assert.Equal("Original", intact.Name);
    }

    [Fact(DisplayName = "SaveManyAsync requires SharedTenantWriteScope before overwriting a * row")]
    public async Task SaveManyAsync_WhenAgnosticRow_NamedTenantThrowsAndScopePreservesStar()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var host = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantB = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-b"));
        await host.SaveAsync(Definition("def-star", "Star", Tenant.AgnosticTenantId, definitionId: "shared"));

        await Assert.ThrowsAsync<WorkflowDefinitionEditConflictException>(() =>
            tenantB.SaveManyAsync([
                Definition("def-b-new", "ShouldNotLand", "tenant-b", definitionId: "other"),
                Definition("def-star", "Overwritten", null, definitionId: "shared")
            ]));

        Assert.Null(backing.FindById("def-b-new"));
        Assert.Equal(Tenant.AgnosticTenantId, backing.FindById("def-star")?.TenantId);

        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
            await tenantB.SaveManyAsync([Definition("def-star", "UpdatedStar", null, definitionId: "shared")]);

        var updated = backing.FindById("def-star");
        Assert.NotNull(updated);
        Assert.Equal(Tenant.AgnosticTenantId, updated.TenantId);
        Assert.Equal("UpdatedStar", updated.Name);
    }

    [Fact(DisplayName = "DI-resolved store with registered ITenantAccessor and tenancy disabled keeps saves unstamped and unrestricted")]
    public async Task SaveAsync_WhenRegisteredTenantAccessorAndTenancyDisabled_AllowsOverwriteAndKeepsNullTenantId()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new MemoryStore<WorkflowDefinition>());
        services.TryAddSingleton<ITenantAccessor, DefaultTenantAccessor>();
        services.Configure<TenantsOptions>(options => options.IsEnabled = false);
        services.TryAddTenancyStatus();
        services.AddScoped<MemoryWorkflowDefinitionStore>();
        await using var provider = services.BuildServiceProvider();

        var backing = provider.GetRequiredService<MemoryStore<WorkflowDefinition>>();
        backing.Save(Definition("def-star", "Star", Tenant.AgnosticTenantId, definitionId: "shared"), x => x.Id);

        using var scope = provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<MemoryWorkflowDefinitionStore>();
        await store.SaveAsync(Definition("def-star", "Updated", tenantId: null, definitionId: "shared"));
        await store.SaveAsync(Definition("def-new", "New", tenantId: null));

        var updatedStar = backing.FindById("def-star");
        Assert.NotNull(updatedStar);
        Assert.Null(updatedStar.TenantId);
        Assert.Equal("Updated", updatedStar.Name);
        Assert.Null(backing.FindById("def-new")?.TenantId);
    }

    [Fact(DisplayName = "TryUpdateLatestAsync ignores ungranted * rows and succeeds inside SharedTenantWriteScope")]
    public async Task TryUpdateLatestAsync_WhenOnlyAgnosticRowExists_RequiresSharedTenantWriteScope()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var host = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        await host.SaveAsync(Definition("def-star", "Star", Tenant.AgnosticTenantId, definitionId: "shared"));

        var denied = await tenantA.TryUpdateLatestAsync(
            new WorkflowDefinitionFilter { DefinitionId = "shared", VersionOptions = VersionOptions.Latest },
            _ => true,
            current =>
            {
                var copy = current.ShallowClone();
                copy.Name = "Hijacked";
                return copy;
            });

        Assert.Equal(WorkflowDefinitionUpdateOutcome.NotFound, denied.Outcome);
        Assert.Equal("Star", backing.FindById("def-star")?.Name);

        using (SharedTenantWriteScope.Enter<WorkflowDefinition>())
        {
            var granted = await tenantA.TryUpdateLatestAsync(
                new WorkflowDefinitionFilter { DefinitionId = "shared", VersionOptions = VersionOptions.Latest },
                _ => true,
                current =>
                {
                    var copy = current.ShallowClone();
                    copy.Name = "UpdatedStar";
                    return copy;
                });

            Assert.Equal(WorkflowDefinitionUpdateOutcome.Updated, granted.Outcome);
        }

        var stored = backing.FindById("def-star");
        Assert.NotNull(stored);
        Assert.Equal(Tenant.AgnosticTenantId, stored.TenantId);
        Assert.Equal("UpdatedStar", stored.Name);
    }

    [Fact(DisplayName = "SaveAsync allows same-tenant updates and preserves the existing TenantId when omitted")]
    public async Task SaveAsync_WhenSameTenantUpdatesRow_UpdatesAndPreservesTenantId()
    {
        var backing = new MemoryStore<WorkflowDefinition>();
        var tenantA = new MemoryWorkflowDefinitionStore(backing, new TestTenantAccessor("tenant-a"));
        await tenantA.SaveAsync(Definition("def-a", "Original", "tenant-a", definitionId: "order"));

        await tenantA.SaveAsync(Definition("def-a", "Updated", tenantId: null, definitionId: "order"));

        var stored = backing.FindById("def-a");
        Assert.NotNull(stored);
        Assert.Equal("tenant-a", stored.TenantId);
        Assert.Equal("Updated", stored.Name);
    }

    private static MemoryWorkflowDefinitionStore CreateStore(string tenantId) =>
        new(new MemoryStore<WorkflowDefinition>(), new TestTenantAccessor(tenantId));

    private static async Task SeedMixedTenantsAsync(MemoryWorkflowDefinitionStore store)
    {
        await store.SaveAsync(Definition("def-a", "A", "tenant-a"));
        await store.SaveAsync(Definition("def-b", "B", "tenant-b"));
        await store.SaveAsync(Definition("def-star", "Star", Tenant.AgnosticTenantId));
    }

    private static WorkflowDefinition Definition(string id, string name, string? tenantId, string? definitionId = null) =>
        new()
        {
            Id = id,
            DefinitionId = definitionId ?? id,
            Name = name,
            TenantId = tenantId,
            Version = 1,
            IsLatest = true,
            MaterializerName = "Json"
        };
}
