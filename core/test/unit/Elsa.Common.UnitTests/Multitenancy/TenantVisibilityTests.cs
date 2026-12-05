using Elsa.Common.Entities;
using Elsa.Common.Multitenancy;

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
    [InlineData("tenant-a", "tenant-a", false, true)]
    [InlineData(Tenant.AgnosticTenantId, "tenant-a", false, false)]
    [InlineData("tenant-b", "tenant-a", false, false)]
    [InlineData(null, Tenant.DefaultTenantId, false, true)]
    [InlineData(null, "tenant-a", false, false)]
    [InlineData(Tenant.DefaultTenantId, Tenant.DefaultTenantId, false, true)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.AgnosticTenantId, false, false)]
    [InlineData(Tenant.AgnosticTenantId, "tenant-a", true, true)]
    [InlineData("tenant-a", "tenant-a", true, false)]
    [InlineData(Tenant.AgnosticTenantId, Tenant.AgnosticTenantId, true, true)]
    [InlineData("tenant-a", Tenant.AgnosticTenantId, true, false)]
    public void IsPublicationTenant_ResetsOnlyTheTenantBeingPublished(string? versionTenantId, string ambientTenantId, bool sharedWriteGranted, bool expected)
    {
        Assert.Equal(expected, TenantVisibility.IsPublicationTenant(versionTenantId, ambientTenantId, sharedWriteGranted));
        var matched = new[] { Entity(versionTenantId) }.AsQueryable()
            .WherePublicationTenant(ambientTenantId, sharedWriteGranted)
            .Any();
        Assert.Equal(expected, matched);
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

    private static TestEntity Entity(string? tenantId) => new()
    {
        Id = tenantId ?? "null",
        TenantId = tenantId
    };

    private sealed class TestEntity : Entity;
}
