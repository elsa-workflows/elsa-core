using Dapper;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Exceptions;
using Elsa.Identity.HostedServices;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Persistence.Dapper.Modules.Identity.Records;
using Elsa.Persistence.Dapper.Modules.Identity.Stores;
using Elsa.Persistence.Dapper.Services;
using Elsa.Workflows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// Tenant-safe Dapper role lookups and saves (elsa-core#8615, #8618). Role IDs are no longer derived from the name, so
/// <see cref="RoleFilter.Ids"/> must match the Id column, and saving must never move another tenant's row.
/// </summary>
public sealed class DapperRoleStoreTests : IDisposable
{
    private readonly string _databasePath = Path.Join(Path.GetTempPath(), $"elsa-dapper-roles-{Guid.NewGuid():N}.db");
    private readonly string _connectionString;
    private readonly DapperRoleStore _store;
    private readonly RoleTestTenantAccessor _tenantAccessor = new();

    public DapperRoleStoreTests()
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        connection.Execute("""
                           create table Roles (
                               Id text not null primary key,
                               Name text not null,
                               Permissions text not null,
                               TenantId text null
                           );
                           """);

        _store = new(new Store<RoleRecord>(new SqliteDbConnectionProvider(_connectionString), _tenantAccessor, "Roles"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task DefaultTenantCanSeeLegacyRoleWithNullOrEmptyTenant(string? tenantId)
    {
        // Arrange: a legacy role whose TenantId is NULL or empty. The default tenant must see it.
        await using (var connection = new SqliteConnection(_connectionString))
        {
            await connection.ExecuteAsync(
                "insert into Roles (Id, Name, Permissions, TenantId) values ('admin', 'admin', 'perm-star', @tenantId)",
                new { tenantId });
        }

        // Act: the default tenant looks the role up the way AdminUserInitializer does.
        using var defaultTenant = _tenantAccessor.PushContext(Tenant.Default);
        var byId = await _store.FindAsync(new RoleFilter { Id = "admin" });
        var byName = (await _store.FindManyAsync(new RoleFilter { Name = "admin" })).ToList();

        // Assert
        Assert.NotNull(byId);
        Assert.Equal("admin", byId.Name);
        Assert.Equal(["admin"], byName.Select(x => x.Id));

        using (_tenantAccessor.PushContext(TenantB()))
            Assert.Null(await _store.FindAsync(new RoleFilter { Id = "admin" }));
    }

    [Fact]
    public async Task AdminSeederReusesALegacyNullTenantAdminRoleInsteadOfCreatingADuplicate()
    {
        // Arrange
        await using (var connection = new SqliteConnection(_connectionString))
        {
            await connection.ExecuteAsync(
                "insert into Roles (Id, Name, Permissions, TenantId) values ('admin', 'admin', 'perm-star', null)");
        }

        using var defaultTenant = _tenantAccessor.PushContext(Tenant.Default);
        var roleManager = Substitute.For<IRoleManager>();
        var initializer = new AdminUserInitializer(
            Substitute.For<IUserStore>(),
            _store,
            Substitute.For<IUserManager>(),
            roleManager,
            Options.Create(new DefaultAdminUserOptions
            {
                AdminRoleName = "admin",
                AdminRolePermissions = ["perm-star"]
            }),
            NullLogger<AdminUserInitializer>.Instance);

        // Act
        await initializer.ExecuteAsync(CancellationToken.None);

        // Assert
        await roleManager.DidNotReceiveWithAnyArgs().CreateRoleAsync(default!);
        Assert.Equal([("admin", "admin", "perm-star", null)], LoadRoles());
    }

    [Fact]
    public async Task LegacyNameDerivedIdStillResolvesByIdAndIds()
    {
        using var tenantScope = _tenantAccessor.PushContext(TenantA());
        await _store.SaveAsync(Role("admin", "admin", "perm-a"));

        var byId = await _store.FindAsync(new RoleFilter { Id = "admin" });
        var byIds = (await _store.FindManyAsync(new RoleFilter { Ids = ["admin"] })).ToList();

        Assert.NotNull(byId);
        Assert.Equal("admin", byId.Name);
        Assert.Equal(["admin"], byIds.Select(x => x.Id));
    }

    [Fact]
    public async Task GeneratedIdResolvesThroughIdsAndIdsDoNotMatchTheName()
    {
        using var tenantScope = _tenantAccessor.PushContext(TenantA());
        await _store.SaveAsync(Role("role-generated-1", "admin", "perm-a"));

        var byIds = (await _store.FindManyAsync(new RoleFilter { Ids = ["role-generated-1"] })).ToList();
        var byNameAsId = (await _store.FindManyAsync(new RoleFilter { Ids = ["admin"] })).ToList();
        var byId = await _store.FindAsync(new RoleFilter { Id = "role-generated-1" });

        Assert.Equal(["role-generated-1"], byIds.Select(x => x.Id));
        Assert.Empty(byNameAsId);
        Assert.NotNull(byId);
        Assert.Equal("admin", byId.Name);
    }

    [Fact]
    public async Task NameFilterMatchesOnlyThatNameInTheCurrentTenant()
    {
        using (_tenantAccessor.PushContext(TenantA()))
        {
            await _store.SaveAsync(Role("role-a-admin", "admin", "perm-a"));
            await _store.SaveAsync(Role("role-a-operators", "operators", "perm-a"));
        }

        using (_tenantAccessor.PushContext(TenantB()))
            await _store.SaveAsync(Role("role-b-admin", "admin", "perm-b"));

        using var tenantScope = _tenantAccessor.PushContext(TenantA());
        var byName = (await _store.FindManyAsync(new RoleFilter { Name = "admin" })).ToList();
        await _store.DeleteAsync(new RoleFilter { Name = "operators" });
        var remaining = (await _store.FindManyAsync(new RoleFilter())).ToList();

        Assert.Equal(["role-a-admin"], byName.Select(x => x.Id));
        Assert.Equal(["role-a-admin"], remaining.Select(x => x.Id));

        using (_tenantAccessor.PushContext(TenantB()))
            Assert.Equal(["role-b-admin"], (await _store.FindManyAsync(new RoleFilter())).Select(x => x.Id));
    }

    [Fact]
    public async Task TwoTenantsCanHoldASameNamedRole()
    {
        using (_tenantAccessor.PushContext(TenantA()))
            await _store.SaveAsync(Role("role-a", "operators", "perm-a"));

        using (_tenantAccessor.PushContext(TenantB()))
            await _store.SaveAsync(Role("role-b", "operators", "perm-b"));

        Role? tenantARole;
        using (_tenantAccessor.PushContext(TenantA()))
            tenantARole = await _store.FindAsync(new RoleFilter { Id = "role-a" });

        Role? tenantBRole;
        using (_tenantAccessor.PushContext(TenantB()))
            tenantBRole = await _store.FindAsync(new RoleFilter { Id = "role-b" });

        Assert.Equal(("operators", "tenant-a"), (tenantARole?.Name, tenantARole?.TenantId));
        Assert.Equal(("operators", "tenant-b"), (tenantBRole?.Name, tenantBRole?.TenantId));
    }

    [Fact]
    public async Task ARoleInTenantAIsInvisibleToTenantB()
    {
        using (_tenantAccessor.PushContext(TenantA()))
            await _store.SaveAsync(Role("role-a", "operators", "perm-a"));

        using var tenantScope = _tenantAccessor.PushContext(TenantB());

        Assert.Null(await _store.FindAsync(new RoleFilter { Id = "role-a" }));
        Assert.Empty(await _store.FindManyAsync(new RoleFilter { Ids = ["role-a"] }));
        Assert.Empty(await _store.FindManyAsync(new RoleFilter()));
    }

    [Fact]
    public async Task SavingCannotTakeOverAnotherTenantsRow()
    {
        using (_tenantAccessor.PushContext(TenantA()))
        {
            await _store.SaveAsync(Role("admin", "admin", "perm-a"));
            await _store.SaveAsync(Role("admin", "admin", "perm-a-updated"));
        }

        Exception? exception;
        using (_tenantAccessor.PushContext(TenantB()))
            exception = await Record.ExceptionAsync(() => _store.SaveAsync(Role("admin", "admin", "perm-b")));

        var duplicate = Assert.IsType<DuplicateIdentityException>(exception);
        Assert.Contains("another tenant", duplicate.Message, StringComparison.Ordinal);
        Assert.Equal([("admin", "admin", "perm-a-updated", "tenant-a")], LoadRoles());
    }

    [Fact]
    public async Task CreateRoleWithIdOwnedByAnotherTenantThrowsDuplicateIdentityException()
    {
        using (_tenantAccessor.PushContext(TenantA()))
            await _store.SaveAsync(Role("shared-role-id", "Operators A", "perm-a"));

        DuplicateIdentityException exception;
        using (_tenantAccessor.PushContext(TenantB()))
        {
            var manager = new RoleManager(_store, new StoreBasedRoleProvider(_store), _tenantAccessor, new GuidIdentityGenerator());
            exception = await Assert.ThrowsAsync<DuplicateIdentityException>(() =>
                manager.CreateRoleAsync("Operators B", ["perm-b"], "shared-role-id"));
        }

        Assert.Contains("another tenant", exception.Message, StringComparison.Ordinal);
        Assert.Equal([("shared-role-id", "Operators A", "perm-a", "tenant-a")], LoadRoles());
    }

    [Fact]
    public async Task SavingCannotTakeOverATenantAgnosticRow()
    {
        await using (var connection = new SqliteConnection(_connectionString))
        {
            await connection.ExecuteAsync(
                "insert into Roles (Id, Name, Permissions, TenantId) values ('admin', 'admin', 'perm-star', @tenantId)",
                new { tenantId = Tenant.AgnosticTenantId });
        }

        Exception? exception;
        using (_tenantAccessor.PushContext(TenantB()))
            exception = await Record.ExceptionAsync(() => _store.SaveAsync(Role("admin", "admin", "perm-b")));

        var duplicate = Assert.IsType<DuplicateIdentityException>(exception);
        Assert.Contains("tenant-agnostic ('*')", duplicate.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("another tenant", duplicate.Message, StringComparison.Ordinal);
        Assert.Equal([("admin", "admin", "perm-star", Tenant.AgnosticTenantId)], LoadRoles());
    }

    [Fact]
    public async Task UpdatingAnOwnedRoleChangesOnlyThatTenantsRow()
    {
        using (_tenantAccessor.PushContext(TenantA()))
            await _store.SaveAsync(Role("role-a", "operators", "perm-a"));

        using (_tenantAccessor.PushContext(TenantB()))
            await _store.SaveAsync(Role("role-b", "operators", "perm-b"));

        using (_tenantAccessor.PushContext(TenantA()))
            await _store.SaveAsync(Role("role-a", "Operators", "perm-a-updated"));

        Assert.Equal(
            [
                ("role-a", "Operators", "perm-a-updated", "tenant-a"),
                ("role-b", "operators", "perm-b", "tenant-b")
            ],
            LoadRoles());
    }

    public void Dispose() => File.Delete(_databasePath);

    private IReadOnlyList<(string Id, string Name, string Permissions, string? TenantId)> LoadRoles()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<(string, string, string, string?)>("select Id, Name, Permissions, TenantId from Roles order by Id").ToList();
    }

    private static Tenant TenantA() => new() { Id = "tenant-a" };
    private static Tenant TenantB() => new() { Id = "tenant-b" };

    private static Role Role(string id, string name, string permission) => new()
    {
        Id = id,
        Name = name,
        Permissions = [permission]
    };
}
