using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Testing.Shared.Multitenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace Elsa.Identity.UnitTests.Providers;

public class ConfigurationBasedUserProviderTests
{
    [Fact]
    public async Task FindManyAsync_HidesOtherTenantsAndKeepsTenantAgnosticUsersVisible()
    {
        var provider = CreateProvider("tenant-a",
            CreateUser("user-a", "alice", "tenant-a"),
            CreateUser("user-b", "alice", "tenant-b"),
            CreateUser("user-star", "alice", Tenant.AgnosticTenantId));

        var found = (await provider.FindManyAsync(new UserFilter { Name = "alice" })).ToList();

        Assert.Equal(2, found.Count);
        Assert.Contains(found, x => x.Id == "user-a");
        Assert.Contains(found, x => x.Id == "user-star");
        Assert.DoesNotContain(found, x => x.Id == "user-b");
    }

    [Fact]
    public async Task FindByNameAsync_ReturnsNullWhenOnlyAnotherTenantHasThatUser()
    {
        var provider = CreateProvider("tenant-a",
            CreateUser("user-b", "alice", "tenant-b"));

        var found = await provider.FindByNameAsync("alice");

        Assert.Null(found);
    }

    [Fact]
    public async Task FindByNameAsync_ReturnsTenantAgnosticUserWhenCurrentTenantHasNoOwnUser()
    {
        var provider = CreateProvider("tenant-a",
            CreateUser("user-b", "alice", "tenant-b"),
            CreateUser("user-star", "alice", Tenant.AgnosticTenantId));

        var found = await provider.FindByNameAsync("alice");

        Assert.NotNull(found);
        Assert.Equal("user-star", found.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindAsync_PrefersTenantOwnedUserOverTenantAgnosticRegardlessOfOrder(bool agnosticFirst)
    {
        var tenantUser = CreateUser("user-a", "alice", "tenant-a");
        var sharedUser = CreateUser("user-star", "alice", Tenant.AgnosticTenantId);
        var otherTenantUser = CreateUser("user-b", "alice", "tenant-b");
        var users = agnosticFirst
            ? new[] { otherTenantUser, sharedUser, tenantUser }
            : new[] { otherTenantUser, tenantUser, sharedUser };
        var provider = CreateProvider("tenant-a", users);

        var found = await provider.FindAsync(new UserFilter { Name = "alice" });

        Assert.NotNull(found);
        Assert.Equal("user-a", found.Id);
    }

    [Fact]
    public async Task FindAsync_OnNamedTenant_HidesNullAndEmptyTenantIdUsers()
    {
        var provider = CreateProvider("tenant-a",
            CreateUser("user-null", "alice", null),
            CreateUser("user-empty", "bob", Tenant.DefaultTenantId));

        Assert.Null(await provider.FindAsync(new UserFilter { Name = "alice" }));
        Assert.Null(await provider.FindAsync(new UserFilter { Name = "bob" }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task FindAsync_OnDefaultTenant_IncludesNullAndEmptyTenantIdAndHidesNamedTenants(string? defaultTenantValue)
    {
        var provider = CreateProvider(Tenant.DefaultTenantId,
            CreateUser("user-a", "alice", "tenant-a"),
            CreateUser("user-star", "alice", Tenant.AgnosticTenantId),
            CreateUser("user-default", "alice", defaultTenantValue));

        var found = await provider.FindAsync(new UserFilter { Name = "alice" });
        var other = await provider.FindAsync(new UserFilter { Id = "user-a" });

        Assert.NotNull(found);
        Assert.Equal("user-default", found.Id);
        Assert.Null(other);
    }

    [Fact]
    public async Task FindManyAsync_WhenTenantAgnosticFilterIsSet_ReturnsAllMatchingUsers()
    {
        var provider = CreateProvider("tenant-a",
            CreateUser("user-a", "alice", "tenant-a"),
            CreateUser("user-b", "alice", "tenant-b"));

        var found = (await provider.FindManyAsync(new UserFilter
        {
            Name = "alice",
            TenantId = "tenant-b",
            TenantAgnostic = true
        })).ToList();

        Assert.Equal("user-b", Assert.Single(found).Id);
    }

    [Fact]
    public async Task PasswordLogin_RejectsOtherTenantUserAndPrefersOwnTenantOverAgnostic()
    {
        var hasher = new DefaultSecretHasher();
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var provider = CreateProvider(tenantAccessor,
            UserWithPassword("user-b", "bob", "tenant-b", "bob-pass", hasher),
            UserWithPassword("user-star", "alice", Tenant.AgnosticTenantId, "shared-pass", hasher),
            UserWithPassword("user-a", "alice", "tenant-a", "tenant-pass", hasher));
        var validator = new DefaultUserCredentialsValidator(provider, hasher);

        var otherTenantLogin = await validator.ValidateAsync("bob", "bob-pass");
        var ownTenantLogin = await validator.ValidateAsync("alice", "tenant-pass");

        Assert.Null(otherTenantLogin);
        Assert.NotNull(ownTenantLogin);
        Assert.Equal("user-a", ownTenantLogin.Id);
        Assert.Equal("tenant-a", ownTenantLogin.TenantId);
    }

    [Fact]
    public async Task ResolvingWithoutTenantAccessor_StillSucceedsWithTenancyOff()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<UsersOptions>>(MsOptions.Create(new UsersOptions
        {
            Users = [CreateUser("user-a", "alice", "tenant-a")]
        }));
        services.AddScoped<ConfigurationBasedUserProvider>();
        await using var serviceProvider = services.BuildServiceProvider();

        var provider = serviceProvider.GetRequiredService<ConfigurationBasedUserProvider>();
        var found = await provider.FindByNameAsync("alice");

        Assert.NotNull(found);
        Assert.Equal("user-a", found.Id);
    }

    private static ConfigurationBasedUserProvider CreateProvider(string ambientTenantId, params User[] users) =>
        CreateProvider(new TestTenantAccessor(ambientTenantId), users);

    private static ConfigurationBasedUserProvider CreateProvider(ITenantAccessor tenantAccessor, params User[] users)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<UsersOptions>>(MsOptions.Create(new UsersOptions { Users = users.ToList() }));
        services.AddSingleton(tenantAccessor);
        services.AddScoped<ConfigurationBasedUserProvider>();
        using var serviceProvider = services.BuildServiceProvider();
        return serviceProvider.GetRequiredService<ConfigurationBasedUserProvider>();
    }

    private static User CreateUser(string id, string name, string? tenantId) =>
        new()
        {
            Id = id,
            Name = name,
            TenantId = tenantId
        };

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
