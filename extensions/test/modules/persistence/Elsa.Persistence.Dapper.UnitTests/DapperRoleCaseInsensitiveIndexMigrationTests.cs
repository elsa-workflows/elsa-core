using Dapper;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Entities;
using Elsa.Persistence.Dapper.Migrations.Identity;
using Elsa.Persistence.Dapper.Modules.Identity.Records;
using Elsa.Persistence.Dapper.Modules.Identity.Stores;
using Elsa.Persistence.Dapper.Services;
using FluentMigrator.Runner;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// The Identity V3_11 case-insensitive unique index on Roles (TenantId, lower(Name)), applied to a database already
/// shaped by V3_10 (elsa-core#9065).
/// </summary>
public sealed class DapperRoleCaseInsensitiveIndexMigrationTests : IDisposable
{
    private const long IdentityV3_10 = 30005;
    private const long IdentityV3_11 = 30006;
    private readonly string _databasePath = Path.Join(Path.GetTempPath(), $"elsa-dapper-role-case-{Guid.NewGuid():N}.db");
    private readonly string _connectionString;

    public DapperRoleCaseInsensitiveIndexMigrationTests()
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();
    }

    [Fact]
    public void MigrationReplacesTheExactIndexWithTheCaseInsensitiveOne()
    {
        MigrateUp(IdentityV3_10);
        InsertRole("admin", "admin", "tenant-a", "perm-a");

        MigrateUp();

        Assert.True(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));
        Assert.False(IndexExists(V3_10.TenantIdNameUniqueIndex));
        Assert.True(VersionApplied(IdentityV3_11));
        Assert.Equal([("admin", "admin", "tenant-a")], LoadRoles());
    }

    [Fact]
    public void ACaseVariantInsertIsRejectedByTheIndex()
    {
        MigrateUp();

        using (var connection = new SqliteConnection(_connectionString))
        {
            connection.Execute("insert into Roles (Id, Name, Permissions, TenantId) values ('admin', 'admin', 'x', 'tenant-a')");

            var sameTenant = Record.Exception(() => connection.Execute(
                "insert into Roles (Id, Name, Permissions, TenantId) values ('admin-cased', 'Admin', 'x', 'tenant-a')"));
            Assert.IsType<SqliteException>(sameTenant);
            Assert.Contains(V3_11.TenantIdLowerNameUniqueIndex, sameTenant.Message, StringComparison.Ordinal);

            // The exact-match index is gone; the case-insensitive one still rejects an exact duplicate.
            Assert.NotNull(Record.Exception(() => connection.Execute(
                "insert into Roles (Id, Name, Permissions, TenantId) values ('admin-dup', 'admin', 'x', 'tenant-a')")));

            // Another tenant may still hold a name that differs only in case from tenant-a's.
            connection.Execute("insert into Roles (Id, Name, Permissions, TenantId) values ('tenant-b-admin', 'Admin', 'x', 'tenant-b')");
        }

        Assert.Equal([("admin", "admin", "tenant-a"), ("tenant-b-admin", "Admin", "tenant-b")], LoadRoles());
    }

    [Fact]
    public async Task TheStoreRejectsACaseVariantNameThroughTheIndex()
    {
        MigrateUp();
        InsertRole("admin", "admin", "tenant-a", "perm-a");

        var tenantAccessor = new RoleTestTenantAccessor();
        var store = CreateStore(tenantAccessor);

        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
            Assert.NotNull(await Record.ExceptionAsync(() => store.SaveAsync(new Role { Id = "role-cased", Name = "Admin", Permissions = ["perm-cased"] })));

        Assert.Equal([("admin", "admin", "tenant-a")], LoadRoles());
    }

    [Fact]
    public void SameTenantCaseVariantsFailTheMigrationAndLeaveRowsUnchanged()
    {
        MigrateUp(IdentityV3_10);
        InsertRole("admin", "admin", "tenant-a", "perm-a");
        InsertRole("admin-cased", "Admin", "tenant-a", "perm-cased");

        var exception = Record.Exception(() => MigrateUp());

        Assert.NotNull(exception);
        var text = exception.ToString();
        Assert.Contains(V3_11.TenantIdLowerNameUniqueIndex, text, StringComparison.Ordinal);
        Assert.Contains("tenant 'tenant-a'", text, StringComparison.Ordinal);
        Assert.Contains("'admin' / 'Admin'", text, StringComparison.Ordinal);
        Assert.Contains("Id=admin, Id=admin-cased", text, StringComparison.Ordinal);
        Assert.False(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));
        Assert.True(IndexExists(V3_10.TenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_11));
        Assert.Equal([("admin", "admin", "tenant-a"), ("admin-cased", "Admin", "tenant-a")], LoadRoles());
    }

    [Fact]
    public void ResolvingTheDuplicatesLetsTheMigrationRunAgain()
    {
        MigrateUp(IdentityV3_10);
        InsertRole("admin", "admin", "tenant-a", "perm-a");
        InsertRole("admin-cased", "Admin", "tenant-a", "perm-cased");
        Assert.NotNull(Record.Exception(() => MigrateUp()));

        using (var connection = new SqliteConnection(_connectionString))
            connection.Execute("update Roles set Name = 'admin-2' where Id = 'admin-cased'");

        MigrateUp();

        Assert.True(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));
        Assert.False(IndexExists(V3_10.TenantIdNameUniqueIndex));
        Assert.True(VersionApplied(IdentityV3_11));
    }

    [Fact]
    public void RollingBackV3_11RestoresTheExactIndex()
    {
        MigrateUp();
        InsertRole("admin", "admin", "tenant-a", "perm-a");
        Assert.True(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));

        MigrateDown(IdentityV3_10);

        Assert.False(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));
        Assert.True(IndexExists(V3_10.TenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_11));
        Assert.True(VersionApplied(IdentityV3_10));
        Assert.Equal([("admin", "admin", "tenant-a")], LoadRoles());
    }

    public void Dispose() => File.Delete(_databasePath);

    private DapperRoleStore CreateStore(ITenantAccessor tenantAccessor) =>
        new(new Store<RoleRecord>(new SqliteDbConnectionProvider(_connectionString), tenantAccessor, "Roles"));

    private void InsertRole(string id, string name, string? tenantId, string permissions)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "insert into Roles (Id, Name, Permissions, TenantId) values (@id, @name, @permissions, @tenantId)",
            new { id, name, permissions, tenantId });
    }

    private IReadOnlyList<(string Id, string Name, string? TenantId)> LoadRoles()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<(string, string, string?)>("select Id, Name, TenantId from Roles order by Id").ToList();
    }

    private bool IndexExists(string name)
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.ExecuteScalar<long>(
            "select count(*) from sqlite_master where type = 'index' and name = @name",
            new { name }) == 1;
    }

    private bool VersionApplied(long version)
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.ExecuteScalar<long>("select count(*) from VersionInfo where Version = @version", new { version }) == 1;
    }

    private void MigrateUp(long? targetVersion = null)
    {
        using var services = CreateMigrator();
        using var scope = services.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();

        if (targetVersion is { } version)
        {
            runner.MigrateUp(version);
        }
        else
        {
            runner.MigrateUp();
        }
    }

    private void MigrateDown(long targetVersion)
    {
        using var services = CreateMigrator();
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(targetVersion);
    }

    private ServiceProvider CreateMigrator() =>
        new ServiceCollection()
            .AddFluentMigratorCore()
            .ConfigureRunner(rb => rb
                .AddSQLite()
                .WithGlobalConnectionString(_connectionString)
                .ScanIn(typeof(Initial).Assembly).For.Migrations())
            .BuildServiceProvider(false);
}
