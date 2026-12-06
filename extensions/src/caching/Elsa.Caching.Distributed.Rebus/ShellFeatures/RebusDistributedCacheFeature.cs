using CShells.Features;
using Elsa.Caching.Distributed.Contracts;
using Elsa.Caching.Distributed.Rebus.Handlers;
using Elsa.Caching.Distributed.Rebus.Messages;
using Elsa.Caching.Distributed.Rebus.Services;
using Elsa.Caching.Distributed.Services;
using Elsa.Caching.ShellFeatures;
using Elsa.ServiceBus.Rebus.Extensions;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Caching.Distributed.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that tells every instance of the shell, over the Rebus broadcast bus, when a change token is triggered, so each
/// instance evicts the cache entries that depend on it.
/// </summary>
/// <remarks>
/// <see cref="DistributedChangeTokenSignaler"/> decorates the shell's change token signaler and publishes each trigger through
/// <see cref="RebusChangeTokenSignalPublisher"/>. Every instance, including the publisher, handles the broadcast and triggers its
/// own token. Nothing goes to the work queue: every instance must receive each signal, and pausing the work bus at drain start
/// does not pause it.
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus Distributed Cache",
    Description = "Broadcasts distributed cache change-token signals to every instance of the shell",
    DependsOn = [typeof(MemoryCacheFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusDistributedCacheFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusBroadcastHandler<TriggerChangeTokenSignalMessage, TriggerChangeTokenSignalHandler>();
        services.AddSingleton<IChangeTokenSignalPublisher, RebusChangeTokenSignalPublisher>();

        // This feature depends on the memory cache feature, so the signaler it decorates is already registered.
        services.Decorate<IChangeTokenSignaler, DistributedChangeTokenSignaler>();
    }
}
