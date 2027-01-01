using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Testing.Shared.Multitenancy;

namespace Elsa.Identity.UnitTests.Services;

public class MemoryUserPasswordLoginSameNameTests
{
    [Fact]
    public async Task PasswordLoginPrefersTheTenantOwnedUserOverATenantAgnosticUserWithTheSameName()
    {
        // Arrange
        var hasher = new DefaultSecretHasher();
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var store = new MemoryUserStore(new MemoryStore<User>(), tenantAccessor);
        await store.SaveAsync(UserWithPassword("a-shared", "alice", Tenant.AgnosticTenantId, "shared-password", hasher));
        await store.SaveAsync(UserWithPassword("z-tenant", "alice", "tenant-a", "tenant-password", hasher));
        var seeded = (await store.FindManyAsync(new UserFilter
        {
            Name = "alice",
            TenantAgnostic = true
        })).ToList();
        Assert.Contains(seeded, user => user.Id == "a-shared");
        Assert.Contains(seeded, user => user.Id == "z-tenant");
        var validator = new DefaultUserCredentialsValidator(new StoreBasedUserProvider(store), hasher);

        // Act
        User? loggedIn;
        using (tenantAccessor.PushContext(new Tenant { Id = "tenant-a", Name = "Tenant A" }))
        {
            loggedIn = await validator.ValidateAsync("alice", "tenant-password");
        }

        // Assert
        Assert.NotNull(loggedIn);
        Assert.Equal("z-tenant", loggedIn.Id);
        Assert.Equal("tenant-a", loggedIn.TenantId);
    }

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
