using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Pipeline;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rebus.Bus;
using Rebus.Config;
using Rebus.Retry.Simple;
using Rebus.ServiceProvider;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that adds the Rebus work bus: it is started when the shell activates, paused at drain start and disposed
/// after drain. The host must set <see cref="RebusOptions.ConfigureTransport"/>; without a transport the bus fails to start.
/// It also adds the per-instance broadcast bus (<see cref="RebusBroadcastBus"/>), which needs
/// <see cref="RebusOptions.ConfigureBroadcastTransport"/> and is not paused at drain start.
/// Queue names are resolved by <see cref="RebusOptions"/> from an optional prefix, this shell's id, and the configured
/// unprefixed names, and the resolved input queue name is passed to the transport. Retry uses
/// <see cref="RebusOptions.MaxDeliveryAttempts"/> and the resolved error queue, set explicitly rather than left to library defaults.
/// </summary>
/// <remarks>
/// <para>
/// In a cluster, this feature assumes the distributed workflow runtime (<c>DistributedRuntimeFeature</c>), because cancelling a
/// workflow instance relies on that runtime's per-workflow-instance run lock.
/// </para>
/// <para>
/// Pausing the work bus at drain start stops its workers, but the transport stays subscribed. A paused instance can therefore
/// still hold up to <see cref="RebusOptions.MaxParallelism"/> messages that it received and did not handle. The RabbitMQ transport
/// limits its prefetch to that number. Those messages are not lost: they are redelivered to another instance, or to this one,
/// when the bus is disposed.
/// </para>
/// <para>
/// Delivery is at-least-once. If a stimulus fails partway, the retry can start a second workflow for a trigger that already
/// ran, as with MassTransit and <c>IStimulusSender</c>.
/// </para>
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus Service Bus",
    Description = "Enables a Rebus work bus for the shell, pauses receiving at drain start, and stops the bus after drain")]
[UsedImplicitly]
public class RebusFeature(ShellSettings settings) : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<RebusOptions>()
            .Validate(o => o.NumberOfWorkers >= 1, $"{nameof(RebusOptions)}.{nameof(RebusOptions.NumberOfWorkers)} must be at least 1.")
            .Validate(o => o.MaxDeliveryAttempts >= 1, $"{nameof(RebusOptions)}.{nameof(RebusOptions.MaxDeliveryAttempts)} must be at least 1.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.InputQueueName), $"{nameof(RebusOptions)}.{nameof(RebusOptions.InputQueueName)} is required.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.ErrorQueueName), $"{nameof(RebusOptions)}.{nameof(RebusOptions.ErrorQueueName)} is required.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.BroadcastQueueName), $"{nameof(RebusOptions)}.{nameof(RebusOptions.BroadcastQueueName)} is required.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.InstanceId), $"{nameof(RebusOptions)}.{nameof(RebusOptions.InstanceId)} is required.");

        // Rebus.ServiceProvider creates the bus with zero workers when startAutomatically is false, and registers it under the key.
        services.AddRebus(
            (configure, provider) =>
            {
                var options = provider.GetRequiredService<IOptions<RebusOptions>>().Value;
                var configureTransport = options.ConfigureTransport
                                         ?? throw new InvalidOperationException(
                                             $"No Rebus transport is configured. Set {nameof(RebusOptions)}.{nameof(RebusOptions.ConfigureTransport)} to configure RabbitMQ, Azure Service Bus or, for tests, the in-memory transport.");

                var shellId = settings.Id.Name;
                if (string.IsNullOrWhiteSpace(shellId))
                    throw new InvalidOperationException("A shell id is required to resolve Rebus queue names, so two shells never share a queue.");

                var inputQueue = options.ResolveQueueName(options.InputQueueName, shellId);
                var errorQueue = options.ResolveQueueName(options.ErrorQueueName, shellId);

                // Rebus caps the worker count at MaxParallelism (default 5); raise it so a higher configured count is honored on resume.
                return configure
                    .Transport(t => configureTransport(t, inputQueue))
                    .Options(o =>
                    {
                        o.SetMaxParallelism(options.MaxParallelism);
                        o.RetryStrategy(errorQueueName: errorQueue, maxDeliveryAttempts: options.MaxDeliveryAttempts);
                        TenantPipelineConfiguration.Configure(o, provider);
                    });
            },
            isDefaultBus: true,
            key: RebusWorkBus.Key,
            startAutomatically: false);

        services.AddSingleton(sp =>
        {
            // Resolving the default bus creates it, which registers it in IBusRegistry under the work-bus key.
            // Rebus.ServiceProvider 10.8.0: a bus with startAutomatically: false is built with 0 workers via
            // DelayedStartupConfigurationExtensions.Create and stored under the key; GetBus returns that instance.
            _ = sp.GetRequiredService<IBus>();
            var bus = sp.GetRequiredService<IBusRegistry>().GetBus(RebusWorkBus.Key);
            return new RebusWorkBus(bus, sp.GetRequiredService<IOptions<RebusOptions>>(), sp.GetRequiredService<ILogger<RebusWorkBus>>());
        });
        services.AddSingleton(sp => new RebusBroadcastBus(
            settings.Id.Name,
            sp,
            sp.GetRequiredService<IOptions<RebusOptions>>(),
            sp.GetRequiredService<ILogger<RebusBroadcastBus>>()));
        services.AddSingleton<RebusWorkBusIngressSource>();
        services.AddSingleton<IIngressSource>(sp => sp.GetRequiredService<RebusWorkBusIngressSource>());

        // The bus starts in the initializer and stops in the terminator, after drain (and any late publish) has finished.
        services.AddTransient<IShellInitializer, RebusShellLifecycleHandler>();
        services.AddTransient<IShellTerminator, RebusShellLifecycleHandler>();
    }
}
