using System.Collections.Concurrent;
using Elsa.Agents.Activities.ActivityProviders;
using Elsa.Common.Multitenancy;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agents.Activities.Services;

/// <summary>
/// Refreshes the activity descriptors that <see cref="AgentActivityProvider"/> produces from the agent store.
/// Concurrent change notifications are coalesced per tenant so one refresh is running and at most one more is pending on a node.
/// </summary>
public class AgentActivityRegistryRefresher(IServiceScopeFactory scopeFactory, IActivityRegistry activityRegistry, ITenantAccessor tenantAccessor)
{
    // One entry per tenant that has refreshed on this node, so the dictionary is bounded by the tenant count.
    private readonly ConcurrentDictionary<string, TenantRefreshState> _states = new();

    /// <summary>
    /// Requests a refresh for the current tenant and waits until the refresh that includes this request has completed.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = tenantAccessor.TenantId.NormalizeTenantId();
        var state = _states.GetOrAdd(tenantId, _ => new TenantRefreshState());

        Interlocked.Exchange(ref state.Pending, 1);
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            while (Interlocked.Exchange(ref state.Pending, 0) == 1)
            {
                try
                {
                    await RefreshOnceAsync(cancellationToken);
                }
                catch
                {
                    // Keep the pending request so a waiting caller retries instead of returning while the registry still holds stale descriptors.
                    Interlocked.Exchange(ref state.Pending, 1);
                    throw;
                }
            }
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var activityProvider = scope.ServiceProvider.GetRequiredService<AgentActivityProvider>();
        var descriptors = (await activityProvider.GetDescriptorsAsync(cancellationToken)).ToList();

        // An empty agent store is authoritative for the current tenant: unlike workflow definitions, there is no transient
        // empty state to preserve. RefreshDescriptorsAsync ignores an empty result (to keep transient empties from wiping
        // descriptors), so remove the provider's descriptors explicitly. Agent descriptors carry the tenant they were
        // loaded for, so clearing only removes the current tenant's entries.
        if (descriptors.Count == 0)
        {
            activityRegistry.ClearProvider(typeof(AgentActivityProvider));
            return;
        }

        await activityRegistry.RefreshDescriptorsAsync(activityProvider, cancellationToken);
    }

    private sealed class TenantRefreshState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int Pending;
    }
}
