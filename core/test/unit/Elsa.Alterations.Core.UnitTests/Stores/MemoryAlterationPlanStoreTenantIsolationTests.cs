using Elsa.Alterations.Core.Entities;
using Elsa.Alterations.Core.Enums;
using Elsa.Alterations.Core.Filters;
using Elsa.Alterations.Core.Stores;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Testing.Shared.Multitenancy;

namespace Elsa.Alterations.Core.UnitTests.Stores;

/// <summary>
/// Memory alteration plans must honor ambient tenant the same way EF does via
/// <c>SetTenantIdFilter</c> / <c>ApplyTenantId</c>. Contracts have no TenantAgnostic flag.
/// </summary>
public class MemoryAlterationPlanStoreTenantIsolationTests
{
    [Fact(DisplayName = "FindAsync hides other tenants and keeps * visible")]
    public async Task FindAsync_HidesOtherTenants()
    {
        var store = CreateStore("tenant-a", SeedMixedTenants());

        var own = await store.FindAsync(new AlterationPlanFilter { Id = "plan-a" });
        var star = await store.FindAsync(new AlterationPlanFilter { Id = "plan-star" });
        var other = await store.FindAsync(new AlterationPlanFilter { Id = "plan-b" });

        Assert.NotNull(own);
        Assert.Equal("plan-a", own.Id);
        Assert.NotNull(star);
        Assert.Equal("plan-star", star.Id);
        Assert.Null(other);
    }

    [Fact(DisplayName = "CountAsync hides other tenants and keeps * visible")]
    public async Task CountAsync_HidesOtherTenants()
    {
        var store = CreateStore("tenant-a", SeedMixedTenants());

        var count = await store.CountAsync(new AlterationPlanFilter());

        Assert.Equal(2, count);
    }

    [Fact(DisplayName = "CountAsync does not count another tenant's row by Id")]
    public async Task CountAsync_WhenOtherTenant_ReturnsZero()
    {
        var store = CreateStore("tenant-a", SeedMixedTenants());

        var count = await store.CountAsync(new AlterationPlanFilter { Id = "plan-b" });

        Assert.Equal(0, count);
    }

    [Fact(DisplayName = "SaveAsync refuses to overwrite another tenant's row by Id")]
    public async Task SaveAsync_WhenOtherTenantOwnsId_ThrowsAndLeavesExisting()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var tenantA = new MemoryAlterationPlanStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryAlterationPlanStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Plan("shared", "tenant-a"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => tenantB.SaveAsync(Plan("shared", "tenant-b")));
        var remaining = await tenantA.FindAsync(new AlterationPlanFilter { Id = "shared" });

        Assert.Contains("shared", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal("tenant-a", remaining.TenantId);
    }

    [Fact(DisplayName = "SaveAsync refuses a forged owner TenantId from another ambient tenant")]
    public async Task SaveAsync_WhenAmbientForgesOwnerTenantId_ThrowsAndLeavesExisting()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var tenantA = new MemoryAlterationPlanStore(backing, new TestTenantAccessor("tenant-a"));
        var tenantB = new MemoryAlterationPlanStore(backing, new TestTenantAccessor("tenant-b"));
        await tenantA.SaveAsync(Plan("shared", "tenant-a"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => tenantB.SaveAsync(Plan("shared", "tenant-a")));
        var remaining = await tenantA.FindAsync(new AlterationPlanFilter { Id = "shared" });

        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal("tenant-a", remaining.TenantId);
    }

    [Fact(DisplayName = "SaveAsync refuses to overwrite a tenant-agnostic row by Id")]
    public async Task SaveAsync_WhenAgnosticRowExists_NamedTenantThrowsAndLeavesExisting()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var agnostic = new MemoryAlterationPlanStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        var tenantB = new MemoryAlterationPlanStore(backing, new TestTenantAccessor("tenant-b"));
        await agnostic.SaveAsync(Plan("shared", Tenant.AgnosticTenantId));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => tenantB.SaveAsync(Plan("shared", "tenant-b")));
        var remaining = await agnostic.FindAsync(new AlterationPlanFilter { Id = "shared" });

        Assert.Contains("shared", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal(Tenant.AgnosticTenantId, remaining.TenantId);
    }

    [Fact(DisplayName = "SaveAsync refuses a named source when an agnostic writer updates a * row")]
    public async Task SaveAsync_WhenAgnosticAmbientReceivesNamedSource_ThrowsAndLeavesExisting()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var agnostic = new MemoryAlterationPlanStore(backing, new TestTenantAccessor(Tenant.AgnosticTenantId));
        await agnostic.SaveAsync(Plan("shared", Tenant.AgnosticTenantId));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => agnostic.SaveAsync(Plan("shared", "tenant-b")));
        var remaining = await agnostic.FindAsync(new AlterationPlanFilter { Id = "shared" });

        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.NotNull(remaining);
        Assert.Equal(Tenant.AgnosticTenantId, remaining.TenantId);
    }

    [Fact(DisplayName = "SaveAsync still lets an agnostic writer update a * row")]
    public async Task SaveAsync_WhenAmbientIsAgnostic_UpsertsAgnosticRow()
    {
        var store = CreateStore(Tenant.AgnosticTenantId);
        await store.SaveAsync(Plan("shared", Tenant.AgnosticTenantId));
        var updated = Plan("shared", Tenant.AgnosticTenantId);
        updated.Status = AlterationPlanStatus.Completed;

        await store.SaveAsync(updated);

        var found = await store.FindAsync(new AlterationPlanFilter { Id = "shared" });
        Assert.NotNull(found);
        Assert.Equal(AlterationPlanStatus.Completed, found.Status);
        Assert.Equal(Tenant.AgnosticTenantId, found.TenantId);
    }

    [Fact(DisplayName = "SaveAsync still upserts a visible same-tenant row")]
    public async Task SaveAsync_WhenSameTenantOwnsId_Upserts()
    {
        var store = CreateStore("tenant-a");
        await store.SaveAsync(Plan("plan-a", "tenant-a"));
        var updated = Plan("plan-a", "tenant-a");
        updated.Status = AlterationPlanStatus.Completed;

        await store.SaveAsync(updated);

        var found = await store.FindAsync(new AlterationPlanFilter { Id = "plan-a" });
        Assert.NotNull(found);
        Assert.Equal(AlterationPlanStatus.Completed, found.Status);
        Assert.Equal("tenant-a", found.TenantId);
    }

    [Fact(DisplayName = "SaveAsync rejects an incoming TenantId that belongs to another tenant")]
    public async Task SaveAsync_WhenIncomingTenantDiffers_ThrowsAndLeavesExisting()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var store = CreateStore("tenant-a", backing);
        await store.SaveAsync(Plan("plan-a", "tenant-a"));
        var updated = Plan("plan-a", "tenant-b");
        updated.Status = AlterationPlanStatus.Completed;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(updated));
        var stored = backing.FindById("plan-a");

        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.NotNull(stored);
        Assert.Equal(AlterationPlanStatus.Pending, stored.Status);
        Assert.Equal("tenant-a", stored.TenantId);
    }

    [Fact(DisplayName = "SaveAsync stamps the ambient tenant when TenantId is unset")]
    public async Task SaveAsync_WhenTenantIdUnset_StampsAmbientTenant()
    {
        var store = CreateStore("tenant-a");
        var plan = Plan("plan-new", tenantId: null);

        await store.SaveAsync(plan);

        Assert.Equal("tenant-a", plan.TenantId);
        Assert.Equal("tenant-a", (await store.FindAsync(new AlterationPlanFilter { Id = "plan-new" }))!.TenantId);
    }

    [Fact(DisplayName = "SaveAsync keeps an explicit matching TenantId")]
    public async Task SaveAsync_KeepsExplicitMatchingTenantId()
    {
        var store = CreateStore("tenant-a");
        var explicitTenant = Plan("plan-a", "tenant-a");

        await store.SaveAsync(explicitTenant);

        Assert.Equal("tenant-a", explicitTenant.TenantId);
    }

    [Fact(DisplayName = "SaveAsync rejects an explicit * TenantId from a named tenant")]
    public async Task SaveAsync_WhenNamedTenantWritesAgnosticTenantId_ThrowsAndWritesNothing()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var store = CreateStore("tenant-a", backing);
        var plan = Plan("plan-star", Tenant.AgnosticTenantId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(plan));

        Assert.Equal("The record belongs to a different tenant.", ex.Message);
        Assert.Null(backing.FindById("plan-star"));
    }

    [Fact(DisplayName = "SaveAsync lets a named tenant insert * while SharedTenantWriteScope is active")]
    public async Task SaveAsync_WhenSharedTenantWriteScope_NamedTenantCanInsertAgnosticRow()
    {
        var backing = new MemoryStore<AlterationPlan>();
        var store = CreateStore("tenant-a", backing);
        var plan = Plan("plan-star", Tenant.AgnosticTenantId);

        using (SharedTenantWriteScope.Enter<AlterationPlan>())
        {
            await store.SaveAsync(plan);
        }

        var stored = backing.FindById("plan-star");
        Assert.NotNull(stored);
        Assert.Equal(Tenant.AgnosticTenantId, stored.TenantId);
        Assert.Equal(Tenant.AgnosticTenantId, plan.TenantId);
    }

    [Fact(DisplayName = "CountAsync on the default tenant includes null TenantId rows")]
    public async Task CountAsync_WhenAmbientIsDefault_IncludesNullTenantId()
    {
        var store = StoreWithPreassignedRows(Tenant.DefaultTenantId);

        var count = await store.CountAsync(new AlterationPlanFilter());
        var found = await store.FindAsync(new AlterationPlanFilter { Id = "plan-null" });

        Assert.Equal(1, count);
        Assert.NotNull(found);
        Assert.Equal("plan-null", found.Id);
    }

    [Fact(DisplayName = "SaveAsync with no accessor refuses to overwrite a * row")]
    public async Task SaveAsync_NoAccessor_DoesNotOverwriteAgnosticRow()
    {
        var backing = new MemoryStore<AlterationPlan>();
        backing.Save(Plan("plan-star", Tenant.AgnosticTenantId), x => x.Id);
        var store = new MemoryAlterationPlanStore(backing);
        var incoming = Plan("plan-star", "tenant-a");
        incoming.Status = AlterationPlanStatus.Completed;

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(incoming));
        var remaining = backing.FindById("plan-star");

        Assert.NotNull(remaining);
        Assert.Equal(Tenant.AgnosticTenantId, remaining.TenantId);
        Assert.Equal(AlterationPlanStatus.Pending, remaining.Status);
    }

    [Fact(DisplayName = "SaveAsync with no accessor keeps a stored null TenantId")]
    public async Task SaveAsync_NoAccessor_KeepsNullTenantIdOnExistingRow()
    {
        var backing = new MemoryStore<AlterationPlan>();
        backing.Save(Plan("plan-null", tenantId: null), x => x.Id);
        var store = new MemoryAlterationPlanStore(backing);
        var incoming = Plan("plan-null", "tenant-a");
        incoming.Status = AlterationPlanStatus.Completed;

        await store.SaveAsync(incoming);
        var stored = backing.FindById("plan-null");

        Assert.NotNull(stored);
        Assert.Null(stored.TenantId);
        Assert.Equal(AlterationPlanStatus.Completed, stored.Status);
    }

    [Fact(DisplayName = "CountAsync on a named tenant hides null TenantId rows")]
    public async Task CountAsync_WhenAmbientIsNamed_HidesNullTenantId()
    {
        var store = StoreWithPreassignedRows("tenant-a");

        var count = await store.CountAsync(new AlterationPlanFilter());
        var found = await store.FindAsync(new AlterationPlanFilter { Id = "plan-a" });

        Assert.Equal(1, count);
        Assert.NotNull(found);
        Assert.Equal("plan-a", found.Id);
    }

    private static MemoryAlterationPlanStore CreateStore(string tenantId, MemoryStore<AlterationPlan>? backing = null) =>
        new(backing ?? new MemoryStore<AlterationPlan>(), new TestTenantAccessor(tenantId));

    private static MemoryAlterationPlanStore StoreWithPreassignedRows(string ambientTenantId)
    {
        var backing = new MemoryStore<AlterationPlan>();
        backing.Save(Plan("plan-null", tenantId: null), x => x.Id);
        backing.Save(Plan("plan-a", "tenant-a"), x => x.Id);
        return new MemoryAlterationPlanStore(backing, new TestTenantAccessor(ambientTenantId));
    }

    private static MemoryStore<AlterationPlan> SeedMixedTenants(MemoryStore<AlterationPlan>? backing = null)
    {
        backing ??= new MemoryStore<AlterationPlan>();
        backing.Save(Plan("plan-a", "tenant-a"), x => x.Id);
        backing.Save(Plan("plan-b", "tenant-b"), x => x.Id);
        backing.Save(Plan("plan-star", Tenant.AgnosticTenantId), x => x.Id);
        return backing;
    }

    private static AlterationPlan Plan(string id, string? tenantId) =>
        new()
        {
            Id = id,
            TenantId = tenantId
        };
}
