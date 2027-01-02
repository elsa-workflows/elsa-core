using Elsa.Common;
using Elsa.Nats.Services;
using JetBrains.Annotations;

namespace Elsa.Nats.Tasks;

/// <summary>
/// Periodically reconciles NATS subscriptions with the stored triggers and bookmarks.
/// Binding is idempotent, so this repairs subscriptions whose initial bind failed
/// (for example because the broker was unavailable when indexing ran) without
/// disrupting already-established ones.
/// </summary>
[UsedImplicitly]
internal class ReconcileNatsSubscriptionsTask(INatsSubscriberManager subscriberManager) : RecurringTask
{
    public override Task ExecuteAsync(CancellationToken cancellationToken)
    {
        return subscriberManager.UpdateSubscriptionsAsync(cancellationToken);
    }
}
