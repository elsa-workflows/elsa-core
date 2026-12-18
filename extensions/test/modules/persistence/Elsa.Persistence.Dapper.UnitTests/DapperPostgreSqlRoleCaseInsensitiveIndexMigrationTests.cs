using Dapper;
using Elsa.Persistence.Dapper.Migrations.Identity;
using FluentMigrator.Runner;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Elsa.Persistence.Dapper.UnitTests;

/// <summary>
/// PostgreSQL coverage for the Identity V3_11 case-insensitive role name index (elsa-core#9065): the exact-match
/// V3_10 index is replaced by one on (TenantId, lower(Name)), which rejects a case-variant name within a tenant.
/// </summary>
public sealed class DapperPostgreSqlRoleCaseInsensitiveIndexMigrationTests : IAsyncLifetime
{
    private const long IdentityV3_10 = 30005;
    private const long IdentityV3_11 = 30006;

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:16")
        .WithDatabase("elsa")
        .WithUsername("elsa")
        .WithPassword("elsa")
        .Build();

    private string _connectionString = null!;

    public async Task InitializeAsync()
    {
        try
        {
            await _container.StartAsync();
            _connectionString = _container.GetConnectionString();
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    [Fact(DisplayName = "V3_11 replaces the exact-match role name index with a case-insensitive one and rejects case-variant inserts")]
    public void CaseInsensitiveRoleNameIndex_ReplacesExactIndexAndRejectsCaseVariants()
    {
        MigrateUp(IdentityV3_10);
        InsertRole("admin", "admin", "tenant-a", "perm-a");
        InsertRole("admin-cased", "Admin", "tenant-a", "perm-cased");

        // The V3_11 pre-check reports the seeded case variants and changes nothing.
        var seeded = Record.Exception(() => MigrateUp());
        Assert.NotNull(seeded);
        var text = seeded.ToString();
        Assert.Contains(V3_11.TenantIdLowerNameUniqueIndex, text, StringComparison.Ordinal);
        Assert.Contains("'admin' / 'Admin'", text, StringComparison.Ordinal);
        Assert.False(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));
        Assert.True(IndexExists(V3_10.TenantIdNameUniqueIndex));
        Assert.False(VersionApplied(IdentityV3_11));

        using (var connection = new NpgsqlConnection(_connectionString))
            connection.Execute("""update "Roles" set "Name" = 'admin-2' where "Id" = 'admin-cased'""");

        MigrateUp();

        Assert.True(IndexExists(V3_11.TenantIdLowerNameUniqueIndex));
        Assert.False(IndexExists(V3_10.TenantIdNameUniqueIndex));
        Assert.True(VersionApplied(IdentityV3_11));

        using (var connection = new NpgsqlConnection(_connectionString))
        {
            // A fresh id keeps the primary key out of the way, so the rejection is attributable to the index alone.
            var caseVariant = Record.Exception(() => connection.Execute(
                """insert into "Roles" ("Id", "Name", "Permissions", "TenantId") values ('admin-cased-2', 'Admin', 'x', 'tenant-a')"""));
            Assert.NotNull(caseVariant);
            Assert.Contains(V3_11.TenantIdLowerNameUniqueIndex, caseVariant.Message, StringComparison.Ordinal);

            // Another tenant may still hold a name that differs only in case from tenant-a's.
            connection.Execute(
                """insert into "Roles" ("Id", "Name", "Permissions", "TenantId") values ('tenant-b-admin', 'Admin', 'x', 'tenant-b')""");
        }

        Assert.Equal(
            [("admin", "admin", "tenant-a"), ("admin-cased", "admin-2", "tenant-a"), ("tenant-b-admin", "Admin", "tenant-b")],
            LoadRoles());
    }

    private void InsertRole(string id, string name, string? tenantId, string permissions)
    {
        using var connection = new NpgsqlConnection(_connectionString);
        connection.Execute(
            """insert into "Roles" ("Id", "Name", "Permissions", "TenantId") values (@id, @name, @permissions, @tenantId)""",
            new { id, name, permissions, tenantId });
    }

    private IReadOnlyList<(string Id, string Name, string? TenantId)> LoadRoles()
    {
        using var connection = new NpgsqlConnection(_connectionString);
        return connection.Query<(string, string, string?)>(
            """select "Id", "Name", "TenantId" from "Roles" order by "Id" """).ToList();
    }

    private bool IndexExists(string name)
    {
        using var connection = new NpgsqlConnection(_connectionString);
        return connection.ExecuteScalar<long>(
            "select count(*) from pg_indexes where indexname = @name",
            new { name }) == 1;
    }

    private bool VersionApplied(long version)
    {
        using var connection = new NpgsqlConnection(_connectionString);
        return connection.ExecuteScalar<long>("select count(*) from \"VersionInfo\" where \"Version\" = @version", new { version }) == 1;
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

    private ServiceProvider CreateMigrator() =>
        new ServiceCollection()
            .AddFluentMigratorCore()
            .ConfigureRunner(rb => rb
                .AddPostgres()
                .WithGlobalConnectionString(_connectionString)
                .ScanIn(typeof(Elsa.Persistence.Dapper.Migrations.Runtime.Initial).Assembly).For.Migrations())
            .BuildServiceProvider(false);
}
