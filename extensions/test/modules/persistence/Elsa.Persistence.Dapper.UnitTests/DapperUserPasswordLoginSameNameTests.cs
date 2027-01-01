using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Persistence.Dapper.Migrations.Identity;
using Elsa.Persistence.Dapper.Modules.Identity.Records;
using Elsa.Persistence.Dapper.Modules.Identity.Stores;
using Elsa.Persistence.Dapper.Services;
using FluentMigrator.Runner;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Persistence.Dapper.UnitTests;

public sealed class DapperUserPasswordLoginSameNameTests : IDisposable
{
    private readonly string _databasePath = Path.Join(Path.GetTempPath(), $"elsa-dapper-user-login-same-name-{Guid.NewGuid():N}.db");
    private readonly string _connectionString;
    private readonly RoleTestTenantAccessor _tenantAccessor = new();
    private readonly DapperUserStore _store;

    public DapperUserPasswordLoginSameNameTests()
    {
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString();
        MigrateUp();
        _store = new(new Store<UserRecord>(new SqliteDbConnectionProvider(_connectionString), _tenantAccessor, "Users"));
    }

    public void Dispose() => File.Delete(_databasePath);

    [Fact]
    public async Task PasswordLoginPrefersTheTenantOwnedUserOverATenantAgnosticUserWithTheSameName()
    {
        // Arrange
        var hasher = new DefaultSecretHasher();
        using (_tenantAccessor.PushContext(new Tenant { Id = Tenant.AgnosticTenantId }))
        {
            await _store.SaveAsync(UserWithPassword("a-shared", "alice", Tenant.AgnosticTenantId, "shared-password", hasher));
        }

        using (_tenantAccessor.PushContext(TenantA()))
        {
            await _store.SaveAsync(UserWithPassword("z-tenant", "alice", "tenant-a", "tenant-password", hasher));
        }

        var seeded = (await _store.FindManyAsync(new UserFilter
        {
            Name = "alice",
            TenantAgnostic = true
        })).ToList();
        Assert.Contains(seeded, user => user.Id == "a-shared");
        Assert.Contains(seeded, user => user.Id == "z-tenant");

        var validator = new DefaultUserCredentialsValidator(new StoreBasedUserProvider(_store), hasher);

        // Act
        User? loggedIn;
        using (_tenantAccessor.PushContext(TenantA()))
        {
            loggedIn = await validator.ValidateAsync("alice", "tenant-password");
        }

        // Assert
        Assert.NotNull(loggedIn);
        Assert.Equal("z-tenant", loggedIn.Id);
        Assert.Equal("tenant-a", loggedIn.TenantId);
    }

    private static Tenant TenantA() => new() { Id = "tenant-a" };

    private static User UserWithPassword(string id, string name, string? tenantId, string password, ISecretHasher hasher)
    {
        var hashed = hasher.HashSecret(password);
        return new User
        {
            Id = id,
            Name = name,
            TenantId = tenantId,
            HashedPassword = hashed.EncodeSecret(),
            HashedPasswordSalt = hashed.EncodeSalt()
        };
    }

    private void MigrateUp()
    {
        using var services = new ServiceCollection()
            .AddFluentMigratorCore()
            .ConfigureRunner(rb => rb
                .AddSQLite()
                .WithGlobalConnectionString(_connectionString)
                .ScanIn(typeof(Initial).Assembly).For.Migrations())
            .BuildServiceProvider(false);
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateUp();
    }
}
