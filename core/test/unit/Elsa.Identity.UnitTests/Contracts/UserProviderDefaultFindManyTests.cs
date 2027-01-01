using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;

namespace Elsa.Identity.UnitTests.Contracts;

public class UserProviderDefaultFindManyTests
{
    [Fact]
    public async Task DefaultFindManyAsyncReturnsTheFindAsyncMatch()
    {
        // Arrange
        var match = new User { Id = "user-1", Name = "alice" };
        IUserProvider provider = new FindAsyncOnlyUserProvider { Match = match };

        // Act
        var found = (await provider.FindManyAsync(new UserFilter { Name = "alice" })).ToList();

        // Assert
        Assert.Same(match, Assert.Single(found));
    }

    [Fact]
    public async Task DefaultFindManyAsyncReturnsEmptyWhenFindAsyncMisses()
    {
        // Arrange
        IUserProvider provider = new FindAsyncOnlyUserProvider();

        // Act
        var found = await provider.FindManyAsync(new UserFilter { Name = "alice" });

        // Assert
        Assert.Empty(found);
    }

    private sealed class FindAsyncOnlyUserProvider : IUserProvider
    {
        public User? Match { get; set; }

        public Task<User?> FindAsync(UserFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(Match);
    }
}
