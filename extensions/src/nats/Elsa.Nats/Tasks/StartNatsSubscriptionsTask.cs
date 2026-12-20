using Elsa.Common;
using Elsa.Nats.Services;
using JetBrains.Annotations;

namespace Elsa.Nats.Tasks;

/// <summary>
/// Startup task that initialises NATS subscriptions for all registered
/// workflow triggers and bookmarks at application start.
/// </summary>
[UsedImplicitly]
internal class StartNatsSubscriptionsTask(INatsSubscriberManager subscriberManager) : BackgroundTask
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        return subscriberManager.UpdateSubscriptionsAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await subscriberManager.StopAllAsync(cancellationToken);
    }
}
