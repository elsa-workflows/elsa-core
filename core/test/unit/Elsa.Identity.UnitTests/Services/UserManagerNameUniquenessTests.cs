using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Exceptions;
using Elsa.Identity.Models;
using Elsa.Identity.Services;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.Workflows;
using NSubstitute;

namespace Elsa.Identity.UnitTests.Services;

public class UserManagerNameUniquenessTests
{
    private readonly TestTenantAccessor _tenantAccessor;
    private readonly MemoryUserStore _userStore;
    private readonly UserManager _manager;

    public UserManagerNameUniquenessTests()
    {
        _tenantAccessor = new TestTenantAccessor("tenant-a");
        _userStore = new MemoryUserStore(new MemoryStore<User>(), _tenantAccessor);
        _manager = CreateManager(_userStore, _tenantAccessor);
    }

    [Fact]
    public async Task TwoTenantsSharingAStoreCanEachCreateASameNamedUser()
    {
        var userA = await _manager.CreateUserAsync("alice", "secret-a");

        using (_tenantAccessor.PushContext(new Tenant { Id = "tenant-b", Name = "Tenant B" }))
        {
            var userB = await _manager.CreateUserAsync("alice", "secret-b");

            Assert.NotEqual(userA.User.Id, userB.User.Id);
            Assert.Equal("tenant-b", userB.User.TenantId);
            Assert.Equal("alice", Assert.Single(await _userStore.FindManyAsync(new() { Name = "alice" })).Name);
        }

        Assert.Equal(userA.User.Id, Assert.Single(await _userStore.FindManyAsync(new() { Name = "alice" })).Id);
    }

    [Fact]
    public async Task CreateUserRejectsANameTheTenantAlreadyUses()
    {
        await _manager.CreateUserAsync("alice", "secret-a");

        var exception = await Assert.ThrowsAsync<DuplicateIdentityException>(() => _manager.CreateUserAsync("alice", "secret-b"));

        Assert.Contains("already exists", exception.Message);
        Assert.Single(await _userStore.FindManyAsync(new()));
    }

    [Fact]
    public async Task CreateUserTreatsNullAndEmptyTenantIdsAsTheSameTenant()
    {
        var backing = new MemoryStore<User>();
        backing.Save(new User { Id = "legacy-alice", Name = "alice", TenantId = null }, x => x.Id);
        var tenantAccessor = new TestTenantAccessor(Tenant.DefaultTenantId);
        var store = new MemoryUserStore(backing, tenantAccessor);
        var manager = CreateManager(store, tenantAccessor);

        var exception = await Assert.ThrowsAsync<DuplicateIdentityException>(() => manager.CreateUserAsync("alice", "secret"));

        Assert.Contains("already exists", exception.Message);
        Assert.Equal("legacy-alice", Assert.Single(await store.FindManyAsync(new())).Id);
    }

    [Fact]
    public async Task CreateUserRejectsANameASharedUserAlreadyUses()
    {
        // Arrange
        await _userStore.SaveAsync(new User { Id = "platform-alice", Name = "alice", TenantId = Tenant.AgnosticTenantId });

        // Act
        var exception = await Assert.ThrowsAsync<DuplicateIdentityException>(() => _manager.CreateUserAsync("alice", "secret"));

        // Assert
        Assert.Contains("already exists", exception.Message);
        Assert.Equal("platform-alice", Assert.Single(await _userStore.FindManyAsync(new() { Name = "alice" })).Id);
    }

    [Fact]
    public async Task CreateUserRejectsANameAnyTenantAlreadyUsesWhenCreatingASharedUser()
    {
        // Arrange
        await _manager.CreateUserAsync("alice", "secret-a");

        using (_tenantAccessor.PushContext(new Tenant { Id = Tenant.AgnosticTenantId, Name = "Shared" }))
        {
            // Act
            var exception = await Assert.ThrowsAsync<DuplicateIdentityException>(() => _manager.CreateUserAsync("alice", "secret-star"));

            // Assert
            Assert.Contains("already exists", exception.Message);
        }

        Assert.Equal("tenant-a", Assert.Single(await _userStore.FindManyAsync(new() { Name = "alice" })).TenantId);
    }

    [Fact]
    public async Task CreateUserTrimsTheNameBeforeCheckingForDuplicates()
    {
        var created = await _manager.CreateUserAsync("  alice ", "secret");

        Assert.Equal("alice", created.User.Name);
        await Assert.ThrowsAsync<DuplicateIdentityException>(() => _manager.CreateUserAsync("alice  ", "secret"));
    }

    private static UserManager CreateManager(MemoryUserStore userStore, ITenantAccessor tenantAccessor)
    {
        var identityGenerator = Substitute.For<IIdentityGenerator>();
        var nextId = 0;
        identityGenerator.GenerateId().Returns(_ => $"user-{++nextId}");
        var secretGenerator = Substitute.For<ISecretGenerator>();
        secretGenerator.Generate(Arg.Any<int>()).Returns("generated-secret");
        return new UserManager(identityGenerator, secretGenerator, new DefaultSecretHasher(), userStore, tenantAccessor);
    }
}
