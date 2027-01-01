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
/// The Identity V3.13 unique indexes on Users and Applications (TenantId, Name), applied to a database shaped by the
/// earlier Identity migrations (elsa-core#8617).
/// </summary>
public sealed class DapperUserApplicationNameUniquenessMigrationTests : IDisposable
{
    private const long IdentityV3_3 = 30004;
    private const long IdentityV3_13_Names = 30008;
    private readonly string _databasePath = Path.Join(Path.GetTempPath(), $"elsa-dapper-identity-names-{Guid.NewGuid():N}.db");
    private readonly string _connectionString;

    public DapperUserApplicationNameUniquenessMigrationTests()
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();
    }

    [Fact]
    public async Task ExistingDataWithASameNamedUserAndApplicationInTwoTenantsMigrates()
    {
        MigrateUp(IdentityV3_3);
        InsertUser("user-a", "alice", "tenant-a");
        InsertUser("user-b", "alice", "tenant-b");
        InsertApplication("app-a", "console", "client-a", "tenant-a");
        InsertApplication("app-b", "console", "client-b", "tenant-b");

        MigrateUp(IdentityV3_13_Names);

        Assert.True(IndexExists(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex));
        Assert.True(IndexExists(V3_13_TenantScopedNames.ApplicationsTenantIdNameUniqueIndex));
        Assert.True(VersionApplied(IdentityV3_13_Names));
        Assert.Equal(
            [
                ("user-a", "alice", "tenant-a"),
                ("user-b", "alice", "tenant-b")
            ],
            LoadUsers());
        Assert.Equal(
            [
                ("app-a", "console", "tenant-a"),
                ("app-b", "console", "tenant-b")
            ],
            LoadApplications());

        var tenantAccessor = new RoleTestTenantAccessor();
        var userStore = CreateUserStore(tenantAccessor);
        var applicationStore = CreateApplicationStore(tenantAccessor);

        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
        {
            Assert.Equal("alice", (await userStore.FindAsync(new() { Id = "user-a" }))?.Name);
            Assert.Equal("console", (await applicationStore.FindAsync(new() { Id = "app-a" }))?.Name);
        }

        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-b" }))
        {
            Assert.Equal("alice", (await userStore.FindAsync(new() { Id = "user-b" }))?.Name);
            Assert.Equal("console", (await applicationStore.FindAsync(new() { Id = "app-b" }))?.Name);
        }
    }

    [Fact]
    public void SameTenantExactUserDuplicatesFailTheMigrationAndLeaveRowsUnchanged()
    {
        MigrateUp(IdentityV3_3);
        InsertUser("user-a", "alice", "tenant-a");
        InsertUser("user-a-dup", "alice", "tenant-a");

        var exception = Record.Exception(() => MigrateUp());

        Assert.NotNull(exception);
        var text = exception.ToString();
        Assert.Contains(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex, text, StringComparison.Ordinal);
        Assert.Contains("tenant 'tenant-a'", text, StringComparison.Ordinal);
        Assert.Contains("Id=user-a, Id=user-a-dup", text, StringComparison.Ordinal);
        Assert.Contains("No rows were changed", text, StringComparison.Ordinal);
        Assert.False(IndexExists(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_13_Names));
        Assert.Equal([("user-a", "alice", "tenant-a"), ("user-a-dup", "alice", "tenant-a")], LoadUsers());
    }

    [Fact]
    public void SameTenantExactApplicationDuplicatesFailTheMigrationAndLeaveRowsUnchanged()
    {
        MigrateUp(IdentityV3_3);
        InsertApplication("app-a", "console", "client-a", "tenant-a");
        InsertApplication("app-a-dup", "console", "client-dup", "tenant-a");

        var exception = Record.Exception(() => MigrateUp());

        Assert.NotNull(exception);
        var text = exception.ToString();
        Assert.Contains(V3_13_TenantScopedNames.ApplicationsTenantIdNameUniqueIndex, text, StringComparison.Ordinal);
        Assert.Contains("tenant 'tenant-a'", text, StringComparison.Ordinal);
        Assert.Contains("Id=app-a, Id=app-a-dup", text, StringComparison.Ordinal);
        Assert.Contains("No rows were changed", text, StringComparison.Ordinal);
        Assert.False(IndexExists(V3_13_TenantScopedNames.ApplicationsTenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_13_Names));
        Assert.Equal([("app-a", "console", "tenant-a"), ("app-a-dup", "console", "tenant-a")], LoadApplications());
    }

    [Fact]
    public void SameTenantAdminAndAdminCaseVariantsFailTheSqlServerMySqlPreCheckAndAreAllowedOnSqlite()
    {
        // Arrange
        MigrateUp(IdentityV3_3);
        InsertUser("user-admin", "Admin", "tenant-a");
        InsertUser("user-admin-lower", "admin", "tenant-a");

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        // Act
        var sqlServerMySql = Record.Exception(() => V3_13_TenantScopedNames.ThrowIfDuplicateTenantNames(
            connection,
            transaction: null,
            table: "Users",
            indexName: V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex,
            entityNames: "user names",
            quoted: false,
            StringComparer.OrdinalIgnoreCase));
        var sqlite = Record.Exception(() => V3_13_TenantScopedNames.ThrowIfDuplicateTenantNames(
            connection,
            transaction: null,
            table: "Users",
            indexName: V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex,
            entityNames: "user names",
            quoted: false,
            StringComparer.Ordinal));
        var postgres = Record.Exception(() => V3_13_TenantScopedNames.ThrowIfDuplicateTenantNames(
            connection,
            transaction: null,
            table: "Users",
            indexName: V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex,
            entityNames: "user names",
            quoted: true,
            StringComparer.Ordinal));

        // Assert
        Assert.NotNull(sqlServerMySql);
        var text = sqlServerMySql.ToString();
        Assert.Contains("No rows were changed", text, StringComparison.Ordinal);
        Assert.Contains(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex, text, StringComparison.Ordinal);
        Assert.Contains("'Admin'", text, StringComparison.Ordinal);
        Assert.Contains("'admin'", text, StringComparison.Ordinal);
        Assert.Contains("Id=user-admin, Id=user-admin-lower", text, StringComparison.Ordinal);
        Assert.Null(sqlite);
        Assert.Null(postgres);
        Assert.Equal([("user-admin", "Admin", "tenant-a"), ("user-admin-lower", "admin", "tenant-a")], LoadUsers());
    }

    [Fact]
    public void NullAndEmptyDefaultTenantUserRowsWithTheSameNameFailTheMigrationAndLeaveRowsUnchanged()
    {
        MigrateUp(IdentityV3_3);
        InsertUser("alice-null", "alice", null);
        InsertUser("alice-empty", "alice", "");

        var exception = Record.Exception(() => MigrateUp());

        Assert.NotNull(exception);
        var text = exception.ToString();
        Assert.Contains("tenant (default)", text, StringComparison.Ordinal);
        Assert.Contains("Id=alice-empty, Id=alice-null", text, StringComparison.Ordinal);
        Assert.False(IndexExists(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_13_Names));
        Assert.Equal([("alice-empty", "alice", ""), ("alice-null", "alice", null)], LoadUsers());
    }

    [Fact]
    public void NullAndEmptyDefaultTenantApplicationRowsWithTheSameNameFailTheMigrationAndLeaveRowsUnchanged()
    {
        MigrateUp(IdentityV3_3);
        InsertApplication("app-null", "console", "client-null", null);
        InsertApplication("app-empty", "console", "client-empty", "");

        var exception = Record.Exception(() => MigrateUp());

        Assert.NotNull(exception);
        var text = exception.ToString();
        Assert.Contains("tenant (default)", text, StringComparison.Ordinal);
        Assert.Contains("Id=app-empty, Id=app-null", text, StringComparison.Ordinal);
        Assert.False(IndexExists(V3_13_TenantScopedNames.ApplicationsTenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_13_Names));
        Assert.Equal([("app-empty", "console", ""), ("app-null", "console", null)], LoadApplications());
    }

    [Fact]
    public void ResolvingTheDuplicatesLetsTheMigrationRunAgain()
    {
        MigrateUp(IdentityV3_3);
        InsertUser("user-a", "alice", "tenant-a");
        InsertUser("user-a-dup", "alice", "tenant-a");
        Assert.NotNull(Record.Exception(() => MigrateUp()));

        using (var connection = new SqliteConnection(_connectionString))
            connection.Execute("update Users set Name = 'alice-2' where Id = 'user-a-dup'");

        MigrateUp(IdentityV3_13_Names);

        Assert.True(IndexExists(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex));
        Assert.True(VersionApplied(IdentityV3_13_Names));
    }

    [Fact]
    public async Task AfterTheMigrationASameTenantDuplicateIsRejected()
    {
        MigrateUp(IdentityV3_3);
        InsertUser("user-a", "alice", "tenant-a");
        InsertUser("user-b", "alice", "tenant-b");
        InsertApplication("app-a", "console", "client-a", "tenant-a");
        InsertApplication("app-b", "console", "client-b", "tenant-b");
        MigrateUp(IdentityV3_13_Names);

        var tenantAccessor = new RoleTestTenantAccessor();
        var userStore = CreateUserStore(tenantAccessor);
        var applicationStore = CreateApplicationStore(tenantAccessor);

        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
        {
            Assert.NotNull(await Record.ExceptionAsync(() => userStore.SaveAsync(new User { Id = "user-a-dup", Name = "alice", HashedPassword = "x", HashedPasswordSalt = "s" })));
            Assert.NotNull(await Record.ExceptionAsync(() => applicationStore.SaveAsync(new Application
            {
                Id = "app-a-dup",
                Name = "console",
                ClientId = "client-dup",
                HashedApiKey = "k",
                HashedApiKeySalt = "s",
                HashedClientSecret = "c",
                HashedClientSecretSalt = "cs"
            })));
        }

        await using (var connection = new SqliteConnection(_connectionString))
        {
            Assert.NotNull(await Record.ExceptionAsync(() => connection.ExecuteAsync(
                "insert into Users (Id, Name, HashedPassword, HashedPasswordSalt, Roles, TenantId) values ('raw-dup', 'alice', 'x', 's', '', 'tenant-a')")));
            Assert.NotNull(await Record.ExceptionAsync(() => connection.ExecuteAsync(
                "insert into Applications (Id, ClientId, HashedClientSecret, HashedClientSecretSalt, Name, HashedApiKey, HashedApiKeySalt, Roles, TenantId) values ('raw-app-dup', 'client-raw', 'c', 'cs', 'console', 'k', 's', '', 'tenant-a')")));
        }

        Assert.Equal([("user-a", "alice", "tenant-a"), ("user-b", "alice", "tenant-b")], LoadUsers());
        Assert.Equal([("app-a", "console", "tenant-a"), ("app-b", "console", "tenant-b")], LoadApplications());
    }

    [Fact]
    public async Task TenantAgnosticFindHonorsExplicitTenantId()
    {
        MigrateUp(IdentityV3_13_Names);
        InsertUser("user-a", "alice", "tenant-a");
        InsertUser("user-b", "alice", "tenant-b");

        var tenantAccessor = new RoleTestTenantAccessor();
        var userStore = CreateUserStore(tenantAccessor);

        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-b" }))
        {
            var found = (await userStore.FindManyAsync(new()
            {
                Name = "alice",
                TenantId = "tenant-a",
                TenantAgnostic = true
            })).ToList();

            Assert.Equal("user-a", Assert.Single(found).Id);
            Assert.Equal("tenant-a", found[0].TenantId);

            var one = await userStore.FindAsync(new()
            {
                Name = "alice",
                TenantId = "tenant-a",
                TenantAgnostic = true
            });
            Assert.Equal("user-a", one?.Id);
        }
    }

    [Fact]
    public async Task DeleteWithAnotherTenantsFilterDoesNotDeleteAmbientUsers()
    {
        MigrateUp(IdentityV3_13_Names);
        InsertUser("user-a", "alice", "tenant-a");
        InsertUser("user-b", "alice", "tenant-b");

        var tenantAccessor = new RoleTestTenantAccessor();
        var userStore = CreateUserStore(tenantAccessor);

        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a" }))
        {
            await userStore.DeleteAsync(new() { TenantId = "tenant-b" });
        }

        Assert.Equal(
            [
                ("user-a", "alice", "tenant-a"),
                ("user-b", "alice", "tenant-b")
            ],
            LoadUsers());
    }

    [Fact]
    public void RollingBackTheMigrationDropsTheIndexes()
    {
        MigrateUp(IdentityV3_13_Names);
        Assert.True(IndexExists(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex));
        Assert.True(IndexExists(V3_13_TenantScopedNames.ApplicationsTenantIdNameUniqueIndex));

        MigrateDown(30007);

        Assert.False(IndexExists(V3_13_TenantScopedNames.UsersTenantIdNameUniqueIndex));
        Assert.False(IndexExists(V3_13_TenantScopedNames.ApplicationsTenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_13_Names));
    }

    public void Dispose() => File.Delete(_databasePath);

    private DapperUserStore CreateUserStore(ITenantAccessor tenantAccessor) =>
        new(new Store<UserRecord>(new SqliteDbConnectionProvider(_connectionString), tenantAccessor, "Users"));

    private DapperApplicationStore CreateApplicationStore(ITenantAccessor tenantAccessor) =>
        new(new Store<ApplicationRecord>(new SqliteDbConnectionProvider(_connectionString), tenantAccessor, "Applications"));

    private void InsertUser(string id, string name, string? tenantId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "insert into Users (Id, Name, HashedPassword, HashedPasswordSalt, Roles, TenantId) values (@id, @name, 'x', 's', '', @tenantId)",
            new { id, name, tenantId });
    }

    private void InsertApplication(string id, string name, string clientId, string? tenantId)
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Execute(
            "insert into Applications (Id, ClientId, HashedClientSecret, HashedClientSecretSalt, Name, HashedApiKey, HashedApiKeySalt, Roles, TenantId) values (@id, @clientId, 'c', 'cs', @name, 'k', 's', '', @tenantId)",
            new { id, name, clientId, tenantId });
    }

    private IReadOnlyList<(string Id, string Name, string? TenantId)> LoadUsers()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<(string, string, string?)>("select Id, Name, TenantId from Users order by Id").ToList();
    }

    private IReadOnlyList<(string Id, string Name, string? TenantId)> LoadApplications()
    {
        using var connection = new SqliteConnection(_connectionString);
        return connection.Query<(string, string, string?)>("select Id, Name, TenantId from Applications order by Id").ToList();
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
