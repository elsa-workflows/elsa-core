using Elsa.Common.Entities;
using Elsa.Common.Multitenancy;
using Elsa.Testing.Shared.Multitenancy;

namespace Elsa.Common.UnitTests.Multitenancy;

/// <summary>
/// Mirrors EF <c>SetTenantIdFilter</c>: ambient match, <c>*</c>, and null-on-default-tenant.
/// </summary>
public class TenantVisibilityTests
{
    [Theory]
    [InlineData("tenant-a", "tenant-a", true)]
    [InlineData("tenant-a", "tenant-b", false)]
    [InlineData(Tenant.AgnosticTenantId, "tenant-a", true)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.DefaultTenantId, true)]
    [InlineData(null, Tenant.DefaultTenantId, true)]
    [InlineData(null, "tenant-a", false)]
    [InlineData(Tenant.DefaultTenantId, Tenant.DefaultTenantId, true)]
    [InlineData(Tenant.DefaultTenantId, "tenant-a", false)]
    public void IsVisible_MatchesSetTenantIdFilter(string? entityTenantId, string ambientTenantId, bool expected)
    {
        Assert.Equal(expected, TenantVisibility.IsVisible(entityTenantId, ambientTenantId));
    }

    [Fact]
    public void WhereVisibleToTenant_WhenNotAgnostic_HidesOtherTenants()
    {
        var queryable = new[]
        {
            Entity("tenant-a"),
            Entity("tenant-b"),
            Entity(Tenant.AgnosticTenantId),
            Entity(null)
        }.AsQueryable();

        var visible = queryable.WhereVisibleToTenant("tenant-a").Select(x => x.TenantId).ToList();

        Assert.Equal(2, visible.Count);
        Assert.Contains("tenant-a", visible);
        Assert.Contains(Tenant.AgnosticTenantId, visible);
    }

    [Fact]
    public void WhereVisibleToTenant_WhenAgnostic_ReturnsAllRows()
    {
        var queryable = new[]
        {
            Entity("tenant-a"),
            Entity("tenant-b")
        }.AsQueryable();

        var visible = queryable.WhereVisibleToTenant("tenant-a", tenantAgnostic: true).ToList();

        Assert.Equal(2, visible.Count);
    }

    [Theory]
    [InlineData("tenant-a", "tenant-a", true)]
    [InlineData("tenant-a", "tenant-b", false)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.AgnosticTenantId, true)]
    [InlineData(Tenant.AgnosticTenantId, "tenant-a", false)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.DefaultTenantId, false)]
    [InlineData(null, Tenant.DefaultTenantId, true)]
    [InlineData(null, "tenant-a", false)]
    [InlineData(Tenant.DefaultTenantId, Tenant.DefaultTenantId, true)]
    public void CanReplace_MatchesMemoryAlterationOwnership(string? existingTenantId, string writerTenantId, bool expected)
    {
        Assert.Equal(expected, TenantVisibility.CanReplace(existingTenantId, writerTenantId));
    }

    [Theory]
    [InlineData("tenant-a", "tenant-a", "tenant-a", true)]
    [InlineData("tenant-a", "tenant-b", "tenant-b", false)]
    [InlineData("tenant-a", "tenant-a", "tenant-b", false)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.AgnosticTenantId, Tenant.AgnosticTenantId, true)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.AgnosticTenantId, "tenant-a", false)]
    [InlineData(Tenant.AgnosticTenantId, "tenant-a", "tenant-a", false)]
    [InlineData(Tenant.AgnosticTenantId, "tenant-a", Tenant.AgnosticTenantId, false)]
    [InlineData(null, Tenant.DefaultTenantId, Tenant.DefaultTenantId, true)]
    [InlineData(null, "tenant-a", "tenant-a", false)]
    [InlineData(null, Tenant.DefaultTenantId, "tenant-a", false)]
    public void CanReplaceOwnedRow_GatesNamedRowsOnAmbientNotForgedSource(
        string? existingTenantId,
        string? sourceTenantId,
        string ambientTenantId,
        bool expected)
    {
        Assert.Equal(expected, TenantVisibility.CanReplaceOwnedRow(existingTenantId, sourceTenantId, ambientTenantId));
    }

    [Fact]
    public void WhereVisibleToTenant_WhenAmbientIsDefault_IncludesNullTenantId()
    {
        var queryable = new[]
        {
            Entity(null),
            Entity("tenant-a")
        }.AsQueryable();

        var visible = queryable.WhereVisibleToTenant(Tenant.DefaultTenantId).ToList();

        Assert.Single(visible);
        Assert.Null(visible[0].TenantId);
    }

    [Fact]
    public void WhereOwnedByTenant_WhenNamed_ExcludesAgnosticRows()
    {
        var queryable = new[]
        {
            Entity("tenant-a"),
            Entity("tenant-b"),
            Entity(Tenant.AgnosticTenantId),
            Entity(null)
        }.AsQueryable();

        var owned = queryable.WhereOwnedByTenant(new TestTenantAccessor("tenant-a")).Select(x => x.TenantId).ToList();

        Assert.Equal("tenant-a", Assert.Single(owned));
    }

    [Fact]
    public void WhereOwnedByTenant_WhenSharedTenantWriteScope_IncludesAgnosticRows()
    {
        var queryable = new[]
        {
            Entity("tenant-a"),
            Entity(Tenant.AgnosticTenantId)
        }.AsQueryable();

        using (SharedTenantWriteScope.Enter<TestEntity>())
        {
            var owned = queryable.WhereOwnedByTenant(new TestTenantAccessor("tenant-a")).Select(x => x.TenantId).ToList();

            Assert.Equal(2, owned.Count);
            Assert.Contains("tenant-a", owned);
            Assert.Contains(Tenant.AgnosticTenantId, owned);
        }
    }

    [Fact]
    public void CanWrite_WhenSharedTenantWriteScope_AllowsAgnosticRow()
    {
        var accessor = new TestTenantAccessor("tenant-a");

        using (SharedTenantWriteScope.Enter<TestEntity>())
        {
            Assert.True(TenantVisibility.CanWrite(Tenant.AgnosticTenantId, accessor, typeof(TestEntity)));
        }

        Assert.False(TenantVisibility.CanWrite(Tenant.AgnosticTenantId, accessor, typeof(TestEntity)));
    }

    [Fact]
    public void IsOwnershipEnforced_WhenTenancyOff_IsFalseEvenWithAccessor()
    {
        Assert.False(TenantVisibility.IsOwnershipEnforced(tenancyEnabled: false, new TestTenantAccessor("tenant-a")));
        Assert.False(TenantVisibility.IsOwnershipEnforced(tenancyEnabled: true, tenantAccessor: null));
        Assert.True(TenantVisibility.IsOwnershipEnforced(tenancyEnabled: true, new TestTenantAccessor("tenant-a")));
    }

    [Fact]
    public void CanWrite_WhenTenancyOff_AllowsAgnosticAndNamedRows()
    {
        var accessor = new TestTenantAccessor(Tenant.DefaultTenantId);

        Assert.True(TenantVisibility.CanWrite(Tenant.AgnosticTenantId, accessor, typeof(TestEntity), tenancyEnabled: false));
        Assert.True(TenantVisibility.CanWrite("tenant-a", accessor, typeof(TestEntity), tenancyEnabled: false));
        Assert.False(TenantVisibility.CanWrite(Tenant.AgnosticTenantId, accessor, typeof(TestEntity), tenancyEnabled: true));
        Assert.False(TenantVisibility.CanWrite("tenant-a", accessor, typeof(TestEntity), tenancyEnabled: true));
    }

    [Fact]
    public void WhereOwnedByTenant_WhenTenancyOff_ReturnsEveryRow()
    {
        var queryable = new[]
        {
            Entity("tenant-a"),
            Entity(Tenant.AgnosticTenantId)
        }.AsQueryable();

        var owned = queryable.WhereOwnedByTenant(new TestTenantAccessor(Tenant.DefaultTenantId), tenancyEnabled: false)
            .Select(x => x.TenantId)
            .ToList();

        Assert.Equal(2, owned.Count);
        Assert.Contains("tenant-a", owned);
        Assert.Contains(Tenant.AgnosticTenantId, owned);
    }

    [Fact]
    public void GetWriteTenant_WhenNamedTenantWritesAgnostic_Throws()
    {
        var record = Entity(Tenant.AgnosticTenantId);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            TenantVisibility.GetWriteTenant(record, new TestTenantAccessor("tenant-a")));

        Assert.Equal("The record belongs to a different tenant.", ex.Message);
    }

    [Fact]
    public void GetWriteTenant_WhenSharedTenantWriteScope_AllowsAgnostic()
    {
        var record = Entity(Tenant.AgnosticTenantId);

        using (SharedTenantWriteScope.Enter<TestEntity>())
        {
            Assert.Equal(Tenant.AgnosticTenantId, TenantVisibility.GetWriteTenant(record, new TestTenantAccessor("tenant-a")));
        }
    }

    [Fact]
    public void GetWriteTenant_WhenAmbientIsAgnostic_AllowsAgnosticWithoutScope()
    {
        var record = Entity(Tenant.AgnosticTenantId);

        Assert.Equal(
            Tenant.AgnosticTenantId,
            TenantVisibility.GetWriteTenant(record, new TestTenantAccessor(Tenant.AgnosticTenantId)));
    }

    [Fact]
    public void ClaimWrite_WhenTenancyOff_KeepsIncomingTenant()
    {
        var existing = new TestEntity { Id = "row", TenantId = null };
        var record = new TestEntity { Id = "row", TenantId = "tenant-a" };
        var tenantIdsById = new Dictionary<string, string?>(StringComparer.Ordinal);

        TenantVisibility.ClaimWrite(record, existing, tenantAccessor: null, tenantIdsById, _ => new InvalidOperationException("conflict"));

        Assert.Equal("tenant-a", record.TenantId);
    }

    [Fact]
    public void ClaimWriteKeepingStoredTenant_WhenTenancyOff_KeepsExistingTenant()
    {
        var existing = new TestEntity { Id = "row", TenantId = null };
        var record = new TestEntity { Id = "row", TenantId = "tenant-a" };
        var tenantIdsById = new Dictionary<string, string?>(StringComparer.Ordinal);

        TenantVisibility.ClaimWriteKeepingStoredTenant(record, existing, tenantAccessor: null, tenantIdsById, _ => new InvalidOperationException("conflict"));

        Assert.Null(record.TenantId);
    }

    private static TestEntity Entity(string? tenantId) => new()
    {
        Id = tenantId ?? "null",
        TenantId = tenantId
    };

    private sealed class TestEntity : Entity;
}
