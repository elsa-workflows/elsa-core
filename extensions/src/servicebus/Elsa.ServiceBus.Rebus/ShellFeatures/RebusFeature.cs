using CShells;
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
using Rebus.Bus.Advanced;
using Rebus.Config;
using Rebus.Transport.InMem;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature for enabling a Rebus service bus. The default transport is in-memory so tests and local
/// shells can start without a broker. Production RabbitMQ and Azure Service Bus transports belong in follow-up
/// features that replace this default configurator.
/// </summary>
[ShellFeature(
    DisplayName = "Rebus Service Bus",
    Description = "Enables a Rebus bus for the shell, pauses receiving at drain start, and stops the bus after drain")]
[UsedImplicitly]
public class RebusFeature(ShellFeatureContext context) : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        _ = context;
        services.Configure<RebusOptions>(_ => { });
        services.AddSingleton(new InMemNetwork());
        services.AddRebus((configure, provider) =>
        {
            var options = provider.GetRequiredService<IOptions<RebusOptions>>().Value;
            var network = provider.GetRequiredService<InMemNetwork>();
            return configure
                .Transport(t => t.UseInMemoryTransport(network, options.InputQueueName))
                .Options(o => o.SetNumberOfWorkers(options.NumberOfWorkers));
        });

        services.AddSingleton<IWorkersApi>(sp => sp.GetRequiredService<IBus>().Advanced.Workers);
        services.AddSingleton<RebusWorkerCountController>();
        services.AddSingleton<RebusReceiveIngressSource>();
        services.AddSingleton<IIngressSource>(sp => sp.GetRequiredService<RebusReceiveIngressSource>());

        // The bus stops as a terminator, after drain (and any late publish) has finished.
        services.AddTransient<IShellInitializer, RebusShellLifecycleHandler>();
        services.AddTransient<IShellTerminator, RebusShellLifecycleHandler>();
    }
}
