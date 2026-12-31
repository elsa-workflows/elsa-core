using System.Text.Json;
using Elsa.Authorization;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Permissions;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.UnitTests.Shared;
using FastEndpoints;
using Microsoft.AspNetCore.Http;
using GetRole = Elsa.Identity.Endpoints.Roles.Get.Get;

namespace Elsa.Identity.UnitTests.Endpoints;

/// <summary>
/// <c>GET /identity/roles/{id}</c> returns the same summary as one entry of the role list, or 404 when that id
/// is not visible in the current tenant (#8594).
/// </summary>
[Collection(nameof(FastEndpointsCollection))]
public class GetRoleEndpointTests
{
    private static readonly Tenant TenantB = new() { Id = "tenant-b", Name = "Tenant B" };

    private readonly TestTenantAccessor _tenantAccessor = new("tenant-a");
    private readonly Role _roleA = new()
    {
        Id = "role-a",
        Name = "Operators",
        Permissions = ["workflows:view", "reports:view"],
        TenantId = "tenant-a"
    };
    private readonly Role _roleB = new()
    {
        Id = "role-b",
        Name = "Auditors",
        Permissions = ["audit:view"],
        TenantId = "tenant-b"
    };

    [Fact]
    public async Task ReturnsTheRoleSummary()
    {
        var store = Store(_roleA, _roleB);
        var endpoint = Create("role-a", store);

        await endpoint.HandleAsync(CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, endpoint.HttpContext.Response.StatusCode);
        Assert.Equal("role-a", endpoint.Response.Id);
        Assert.Equal("Operators", endpoint.Response.Name);
        Assert.Equal(["workflows:view", "reports:view"], endpoint.Response.Permissions);
        Assert.Equal("tenant-a", endpoint.Response.TenantId);
        Assert.Equal("role-a", store.LastFilter?.Id);
        Assert.Equal(_tenantAccessor.TenantId, store.LastFilter?.TenantId);

        var body = ReadBody(endpoint);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("role-a", Property(json.RootElement, "id", body).GetString());
        Assert.Equal("Operators", Property(json.RootElement, "name", body).GetString());
        Assert.Equal(["workflows:view", "reports:view"], Property(json.RootElement, "permissions", body).EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal("tenant-a", Property(json.RootElement, "tenantId", body).GetString());
        Assert.DoesNotContain(
            json.RootElement.EnumerateObject(),
            property => string.Equals(property.Name, "roles", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ReturnsNotFoundForAnUnknownId()
    {
        var endpoint = Create("missing", Store(_roleA));

        await endpoint.HandleAsync(CancellationToken.None);

        Assert.Equal(StatusCodes.Status404NotFound, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task DoesNotReturnARoleOwnedByAnotherTenant()
    {
        var hidden = Create("role-b", Store(_roleA, _roleB));
        await hidden.HandleAsync(CancellationToken.None);
        Assert.Equal(StatusCodes.Status404NotFound, hidden.HttpContext.Response.StatusCode);

        using (_tenantAccessor.PushContext(TenantB))
        {
            var visible = Create("role-b", Store(_roleA, _roleB));
            await visible.HandleAsync(CancellationToken.None);

            Assert.Equal(StatusCodes.Status200OK, visible.HttpContext.Response.StatusCode);
            Assert.Equal("role-b", visible.Response.Id);
            Assert.Equal("Auditors", visible.Response.Name);
            Assert.Equal("tenant-b", visible.Response.TenantId);
        }
    }

    [Fact]
    public async Task ReturnsATenantAgnosticRoleToTheCurrentTenant()
    {
        var shared = new Role
        {
            Id = "shared",
            Name = "Platform",
            Permissions = ["*"],
            TenantId = Tenant.AgnosticTenantId
        };
        var endpoint = Create("shared", Store(shared));

        await endpoint.HandleAsync(CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, endpoint.HttpContext.Response.StatusCode);
        Assert.Equal("shared", endpoint.Response.Id);
        Assert.Equal(Tenant.AgnosticTenantId, endpoint.Response.TenantId);
    }

    [Fact]
    public void DeclaresTheSameViewPermissionAsTheRoleList()
    {
        var previous = EndpointSecurityOptions.SecurityIsEnabled;
        EndpointSecurityOptions.SecurityIsEnabled = true;
        try
        {
            var endpoint = Create("role-a", Store(_roleA));

            Assert.Contains("/identity/roles/{id}", endpoint.Definition.Routes);
            Assert.Equal(
                new Permission(IdentityPermissions.Roles, CoreVerbs.View),
                EndpointPermissionRegistry.Find(typeof(GetRole)));
        }
        finally
        {
            EndpointSecurityOptions.SecurityIsEnabled = previous;
        }
    }

    private GetRole Create(string id, FilteringRoleStore store) =>
        Factory.Create<GetRole>(context =>
        {
            context.Request.RouteValues["id"] = id;
            context.Response.Body = new MemoryStream();
        }, store, _tenantAccessor);

    private static FilteringRoleStore Store(params Role[] roles) => new(roles);

    private static JsonElement Property(JsonElement element, string name, string body)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        throw new Xunit.Sdk.XunitException($"Response body is missing '{name}': {body}");
    }

    private static string ReadBody(GetRole endpoint)
    {
        var body = endpoint.HttpContext.Response.Body;
        body.Position = 0;
        using var reader = new StreamReader(body, leaveOpen: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Applies <see cref="RoleFilter"/> and nothing else. The in-memory role store would hide another tenant's
    /// role on its own, so a test built on it would still pass if this endpoint forgot to set <c>TenantId</c>.
    /// </summary>
    private sealed class FilteringRoleStore(IEnumerable<Role> roles) : IRoleStore
    {
        public RoleFilter? LastFilter { get; private set; }

        public Task<Role?> FindAsync(RoleFilter filter, CancellationToken cancellationToken = default)
        {
            LastFilter = filter;
            return Task.FromResult(filter.Apply(roles.AsQueryable()).FirstOrDefault());
        }

        public Task AddAsync(Role role, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(RoleFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SaveAsync(Role role, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IEnumerable<Role>> FindManyAsync(RoleFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
