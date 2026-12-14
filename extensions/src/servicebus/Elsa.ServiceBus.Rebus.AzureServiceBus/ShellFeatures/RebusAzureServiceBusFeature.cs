using CShells.Configuration;
using CShells.Features;
using Elsa.Extensions;
using Elsa.Platform.PackageManifest.Generator.Hints;
using Elsa.ServiceBus.Rebus.AzureServiceBus.Options;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.ServiceBus.Rebus.AzureServiceBus.ShellFeatures;

/// <summary>
/// Configures the Rebus work bus and broadcast bus to use Azure Service Bus as the transport.
/// </summary>
/// <remarks>
/// Binds <see cref="RebusAzureServiceBusOptions"/> from the <c>RebusAzureServiceBus</c> shell configuration section and sets
/// <see cref="RebusOptions.ConfigureTransport"/> and <see cref="RebusOptions.ConfigureBroadcastTransport"/>, which
/// <see cref="RebusFeature"/> calls with the queue names it resolved for the shell. A missing connection string fails when the bus is created.
/// Prefetching is off: a paused instance would hold messages under peek locks that expire during the pause, which raises their
/// delivery count and can dead-letter them. A paused instance therefore holds only the messages its workers are handling.
/// If a stimulus fails partway, the retry can start a second workflow for a trigger that already ran, as with the other transports.
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus Azure Service Bus Transport",
    Description = "Configures Rebus to use Azure Service Bus as the message transport",
    DependsOn = [typeof(RebusFeature)])]
[UsedImplicitly]
[ManifestInfrastructure("azure-service-bus", "service-bus", Reason = "Configures Rebus to use Azure Service Bus as its transport.", Providers = new[] { "Azure Service Bus" }, ConfigurationKeys = new[] { "RebusAzureServiceBus" })]
public class RebusAzureServiceBusFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<RebusAzureServiceBusOptions>()
            .Configure<ShellConfiguration>((options, config) => config.GetSection("RebusAzureServiceBus").Bind(options))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString), $"{nameof(RebusAzureServiceBusOptions)}.{nameof(RebusAzureServiceBusOptions.ConnectionString)} is required.");

        services.AddOptions<RebusOptions>()
            .Configure<IOptions<RebusAzureServiceBusOptions>>((options, azureServiceBus) => options.UseAzureServiceBus(azureServiceBus.Value));
    }
}
