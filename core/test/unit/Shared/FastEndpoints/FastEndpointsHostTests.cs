namespace Elsa.UnitTests.Shared;

/// <summary>
/// Host-building tests inherit this so <see cref="FastEndpointsResolver.Reset"/> runs when the class is disposed,
/// before the host is stopped. Join <see cref="FastEndpointsCollection"/> as well: classes that only use
/// <c>Factory.Create</c> need the collection without this base.
/// </summary>
public abstract class FastEndpointsHostTests : IAsyncLifetime
{
    public virtual Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        FastEndpointsResolver.Reset();
        await DisposeHostAsync();
    }

    protected abstract Task DisposeHostAsync();
}
