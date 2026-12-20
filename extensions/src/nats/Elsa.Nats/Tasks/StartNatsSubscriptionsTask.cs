using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Nats.Services;
using JetBrains.Annotations;

namespace Elsa.Nats.Tasks;

/// <summary>
/// Startup task that initialises NATS subscriptions for all registered
/// workflow triggers and bookmarks at application start.
/// </summary>
[UsedImplicitly]
internal class StartNatsSubscriptionsTask(INatsSubscriberManager subscriberManager, ITenantAccessor tenantAccessor) : BackgroundTask
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        return subscriberManager.UpdateSubscriptionsAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // The subscriber manager is a host-level singleton shared by all tenants, so stopping this
        // task only removes the departing tenant's bindings. Global shutdown is reserved for host disposal.
        await subscriberManager.UnbindTenantAsync(tenantAccessor.TenantId ?? string.Empty, cancellationToken);
    }
}
