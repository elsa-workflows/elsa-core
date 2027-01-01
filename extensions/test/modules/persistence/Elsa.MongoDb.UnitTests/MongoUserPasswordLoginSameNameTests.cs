using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Persistence.MongoDb.Common;
using Elsa.Persistence.MongoDb.Modules.Identity;
using MongoDB.Driver;

namespace Elsa.MongoDb.UnitTests;

public sealed class MongoUserPasswordLoginSameNameTests : IClassFixture<RoleMongoFixture>, IDisposable
{
    private readonly MongoClient _client;
    private readonly MongoUserStore _store;
    private readonly RoleTestTenantAccessor _tenantAccessor = new();

    public MongoUserPasswordLoginSameNameTests(RoleMongoFixture fixture)
    {
        _client = new MongoClient(fixture.ConnectionString);
        var database = _client.GetDatabase($"elsa-user-login-same-name-{Guid.NewGuid():N}");
        _store = new MongoUserStore(new MongoDbStore<User>(database.GetCollection<User>("users"), _tenantAccessor));
    }

    public void Dispose() => _client.Dispose();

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
}
