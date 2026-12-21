using Elsa.Agents.Activities.ActivityProviders;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agents.Activities.Services;

/// <summary>
/// Refreshes the activity descriptors that <see cref="AgentActivityProvider"/> produces from the agent store.
/// Concurrent change notifications are coalesced so one refresh is running and at most one more is pending on a node.
/// </summary>
public class AgentActivityRegistryRefresher(IServiceScopeFactory scopeFactory, IActivityRegistry activityRegistry)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _pending;

    /// <summary>
    /// Requests a refresh and waits until the refresh that includes this request has completed.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Exchange(ref _pending, 1);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            while (Interlocked.Exchange(ref _pending, 0) == 1)
                await RefreshOnceAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var activityProvider = scope.ServiceProvider.GetRequiredService<AgentActivityProvider>();
        var descriptors = (await activityProvider.GetDescriptorsAsync(cancellationToken)).ToList();

        // An empty agent store is authoritative: unlike workflow definitions, there is no transient empty state to preserve.
        // RefreshDescriptorsAsync ignores an empty result (to keep transient empties from wiping descriptors), so remove the provider's descriptors explicitly.
        if (descriptors.Count == 0)
        {
            activityRegistry.ClearProvider(typeof(AgentActivityProvider));
            return;
        }

        await activityRegistry.RefreshDescriptorsAsync(activityProvider, cancellationToken);
    }
}
