using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.ExternalAuthentication.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.ExternalAuthentication.UnitTests.Foundational;

public class HostConnectionAuthorityTests
{
    [Fact]
    public void TenancyOffAllowsAStudioAdmin()
    {
        var actor = StudioAdmin();

        var allowed = HostConnectionAuthority.CanManageHostConnections(actor, tenancyEnabled: false, hostAdministratorTenantIds: [], NullLogger.Instance);

        Assert.True(allowed);
    }

    [Fact]
    public void TenancyOnRefusesATenantBoundAdminWhenTheOptionIsEmpty()
    {
        var actor = TenantAdmin("tenant-a");

        var allowed = HostConnectionAuthority.CanManageHostConnections(actor, tenancyEnabled: true, hostAdministratorTenantIds: [], NullLogger.Instance);

        Assert.False(allowed);
    }

    [Fact]
    public void TenancyOnRefusesADefaultTenantAdminWhenTheOptionIsEmpty()
    {
        var actor = StudioAdmin();

        var allowed = HostConnectionAuthority.CanManageHostConnections(actor, tenancyEnabled: true, hostAdministratorTenantIds: [], NullLogger.Instance);

        Assert.False(allowed);
    }

    [Fact]
    public void TenancyOnAllowsAHostAdministrator()
    {
        var actor = HostAdmin();

        var allowed = HostConnectionAuthority.CanManageHostConnections(actor, tenancyEnabled: true, hostAdministratorTenantIds: [], NullLogger.Instance);

        Assert.True(allowed);
    }

    [Fact]
    public void TenancyOnAllowsAListedTenantIncludingTheDefaultTenant()
    {
        var named = TenantAdmin("tenant-a");
        var defaultTenant = StudioAdmin();

        Assert.True(HostConnectionAuthority.CanManageHostConnections(named, tenancyEnabled: true, ["tenant-a"], NullLogger.Instance));
        Assert.True(HostConnectionAuthority.CanManageHostConnections(defaultTenant, tenancyEnabled: true, [""], NullLogger.Instance));
        Assert.True(HostConnectionAuthority.CanManageHostConnections(defaultTenant, tenancyEnabled: true, [null!], NullLogger.Instance));
    }

    [Fact]
    public void TenancyOnRefusesTenantBWhileTheDefaultTenantIsListed()
    {
        var actor = TenantAdmin("tenant-b");

        var allowed = HostConnectionAuthority.CanManageHostConnections(actor, tenancyEnabled: true, [""], NullLogger.Instance);

        Assert.False(allowed);
    }

    [Fact]
    public void HostAuthorityRequiresNoBoundTenantAndAHostAdministratorClaim()
    {
        Assert.False(TenantPrincipalClaims.HasHostAuthority(StudioAdmin()));
        Assert.False(TenantPrincipalClaims.HasHostAuthority(TenantAdmin("tenant-a")));
        Assert.False(TenantPrincipalClaims.HasHostAuthority(new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(TenantPrincipalClaims.BoundTenant, "tenant-a"),
            new Claim(TenantPrincipalClaims.HostAdministrator, "true")
        ], "test"))));
        Assert.True(TenantPrincipalClaims.HasHostAuthority(HostAdmin()));
        Assert.False(TenantPrincipalClaims.HasHostAuthority(null));
        Assert.False(TenantPrincipalClaims.HasHostAuthority(new ClaimsPrincipal(new ClaimsIdentity())));
    }

    private static ClaimsPrincipal StudioAdmin() => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, "studio-admin"),
        new Claim(TenantPrincipalClaims.BoundTenant, "")
    ], "test"));

    private static ClaimsPrincipal TenantAdmin(string tenantId) => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, "tenant-admin"),
        new Claim(TenantPrincipalClaims.BoundTenant, tenantId)
    ], "test"));

    private static ClaimsPrincipal HostAdmin() => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, "host-admin"),
        new Claim(TenantPrincipalClaims.HostAdministrator, "true")
    ], "test"));
}
