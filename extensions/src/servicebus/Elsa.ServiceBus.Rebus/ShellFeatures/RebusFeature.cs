using CShells.Features;
using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;
using Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;
using Elsa.Workflows.Runtime;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rebus.Bus;
using Rebus.Config;
using Rebus.ServiceProvider;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that adds the Rebus work bus: it is started when the shell activates, paused at drain start and disposed
/// after drain. The host must set <see cref="RebusOptions.ConfigureTransport"/>; without a transport the bus fails to start.
/// </summary>
[ShellFeature(
    DisplayName = "Rebus Service Bus",
    Description = "Enables a Rebus work bus for the shell, pauses receiving at drain start, and stops the bus after drain")]
[UsedImplicitly]
public class RebusFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<RebusOptions>();

        // Rebus.ServiceProvider creates the bus with zero workers when startAutomatically is false, and registers it under the key.
        services.AddRebus(
            (configure, provider) =>
            {
                var options = provider.GetRequiredService<IOptions<RebusOptions>>().Value;
                var configureTransport = options.ConfigureTransport
                                         ?? throw new InvalidOperationException(
                                             $"No Rebus transport is configured. Set {nameof(RebusOptions)}.{nameof(RebusOptions.ConfigureTransport)} to configure RabbitMQ, Azure Service Bus or, for tests, the in-memory transport.");

                // Rebus caps the worker count at MaxParallelism (default 5); raise it so a higher configured count is honored on resume.
                return configure
                    .Transport(configureTransport)
                    .Options(o => o.SetMaxParallelism(Math.Max(options.NumberOfWorkers, global::Rebus.Config.Options.DefaultMaxParallelism)));
            },
            isDefaultBus: true,
            key: RebusWorkBus.Key,
            startAutomatically: false);

        services.AddSingleton(sp =>
        {
            // Resolving the default bus creates it, which registers it in IBusRegistry under the work-bus key.
            _ = sp.GetRequiredService<IBus>();
            var bus = sp.GetRequiredService<IBusRegistry>().GetBus(RebusWorkBus.Key);
            return new RebusWorkBus(bus, sp.GetRequiredService<IOptions<RebusOptions>>());
        });
        services.AddSingleton<RebusWorkBusIngressSource>();
        services.AddSingleton<IIngressSource>(sp => sp.GetRequiredService<RebusWorkBusIngressSource>());

        // The bus starts in the initializer and stops in the terminator, after drain (and any late publish) has finished.
        services.AddTransient<IShellInitializer, RebusShellLifecycleHandler>();
        services.AddTransient<IShellTerminator, RebusShellLifecycleHandler>();
    }
}
