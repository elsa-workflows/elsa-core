using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;

namespace Elsa.Identity.UnitTests.Contracts;

public class ApplicationStoreDefaultFindManyTests
{
    [Fact]
    public async Task DefaultFindManyAsyncReturnsTheFindAsyncMatch()
    {
        // Arrange
        var match = new Application { Id = "app-1", Name = "console" };
        IApplicationStore store = new FindAsyncOnlyApplicationStore { Match = match };

        // Act
        var found = (await store.FindManyAsync(new ApplicationFilter { Name = "console" })).ToList();

        // Assert
        Assert.Same(match, Assert.Single(found));
    }

    [Fact]
    public async Task DefaultFindManyAsyncReturnsEmptyWhenFindAsyncMisses()
    {
        // Arrange
        IApplicationStore store = new FindAsyncOnlyApplicationStore();

        // Act
        var found = await store.FindManyAsync(new ApplicationFilter { Name = "console" });

        // Assert
        Assert.Empty(found);
    }

    private sealed class FindAsyncOnlyApplicationStore : IApplicationStore
    {
        public Application? Match { get; set; }

        public Task SaveAsync(Application application, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteAsync(ApplicationFilter filter, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Application?> FindAsync(ApplicationFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(Match);
    }
}
