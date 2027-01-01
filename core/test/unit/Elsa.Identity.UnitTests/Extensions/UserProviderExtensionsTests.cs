using Elsa.Common.Multitenancy;
using Elsa.Extensions;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using NSubstitute;

namespace Elsa.Identity.UnitTests.Extensions;

public class UserProviderExtensionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindByNameAsyncPrefersTheTenantsOwnUserOverATenantAgnosticOneWhateverTheProviderOrder(bool agnosticFirst)
    {
        // Arrange
        var tenantUser = new User { Id = "z-tenant", Name = "alice", TenantId = "tenant-a" };
        var sharedUser = new User { Id = "a-shared", Name = "alice", TenantId = Tenant.AgnosticTenantId };
        var provider = Substitute.For<IUserProvider>();
        provider.FindManyAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>())
            .Returns(agnosticFirst ? [sharedUser, tenantUser] : [tenantUser, sharedUser]);

        // Act
        var found = await provider.FindByNameAsync("alice");

        // Assert
        Assert.Equal("z-tenant", found?.Id);
    }

    [Fact]
    public async Task FindByNameAsyncUsesTheTenantAgnosticUserWhenThereIsNoTenantOwnedMatch()
    {
        // Arrange
        var sharedUser = new User { Id = "a-shared", Name = "alice", TenantId = Tenant.AgnosticTenantId };
        var provider = Substitute.For<IUserProvider>();
        provider.FindManyAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>()).Returns([sharedUser]);

        // Act
        var found = await provider.FindByNameAsync("alice");

        // Assert
        Assert.Equal("a-shared", found?.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task FindByNameAsyncTreatsNullAndEmptyTenantIdsAsTenantOwned(string? tenantId)
    {
        // Arrange
        var defaultTenantUser = new User { Id = "z-tenant", Name = "alice", TenantId = tenantId };
        var sharedUser = new User { Id = "a-shared", Name = "alice", TenantId = Tenant.AgnosticTenantId };
        var provider = Substitute.For<IUserProvider>();
        provider.FindManyAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>()).Returns([sharedUser, defaultTenantUser]);

        // Act
        var found = await provider.FindByNameAsync("alice");

        // Assert
        Assert.Equal("z-tenant", found?.Id);
    }

    [Fact]
    public async Task FindByNameAsyncKeepsAStoreMatchedNameWithDifferentCasing()
    {
        // Arrange
        var user = new User { Id = "alice-id", Name = "Alice", TenantId = "tenant-a" };
        var provider = Substitute.For<IUserProvider>();
        provider.FindManyAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>()).Returns([user]);

        // Act
        var found = await provider.FindByNameAsync("alice");

        // Assert
        Assert.Equal("alice-id", found?.Id);
    }

    [Fact]
    public async Task FindByNameAsyncPrefersAnExactNameMatchOverACaseVariantInTheSameTenantScope()
    {
        // Arrange
        var exact = new User { Id = "exact", Name = "alice", TenantId = "tenant-a" };
        var variant = new User { Id = "variant", Name = "Alice", TenantId = "tenant-a" };
        var provider = Substitute.For<IUserProvider>();
        provider.FindManyAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>()).Returns([variant, exact]);

        // Act
        var found = await provider.FindByNameAsync("alice");

        // Assert
        Assert.Equal("exact", found?.Id);
    }
}
