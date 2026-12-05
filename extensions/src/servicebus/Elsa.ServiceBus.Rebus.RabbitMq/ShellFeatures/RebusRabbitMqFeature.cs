using CShells.Configuration;
using CShells.Features;
using Elsa.Extensions;
using Elsa.Platform.PackageManifest.Generator.Hints;
using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.RabbitMq.Options;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.ServiceBus.Rebus.RabbitMq.ShellFeatures;

/// <summary>
/// Configures the Rebus work bus and broadcast bus to use RabbitMQ as the transport.
/// </summary>
/// <remarks>
/// Binds <see cref="RebusRabbitMqOptions"/> from the <c>RebusRabbitMq</c> shell configuration section and sets
/// <see cref="RebusOptions.ConfigureTransport"/> and <see cref="RebusOptions.ConfigureBroadcastTransport"/>, which
/// <see cref="RebusFeature"/> calls with the queue names it resolved for the shell. A missing connection string fails when the bus is created.
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus RabbitMQ Transport",
    Description = "Configures Rebus to use RabbitMQ as the message transport",
    DependsOn = [typeof(RebusFeature)])]
[UsedImplicitly]
[ManifestInfrastructure("rabbitmq-broker", "message-broker", Reason = "Configures Rebus to use RabbitMQ as its transport.", Providers = new[] { "RabbitMQ" }, ConfigurationKeys = new[] { "RebusRabbitMq" })]
public class RebusRabbitMqFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<RebusRabbitMqOptions>()
            .Configure<ShellConfiguration>((options, config) => config.GetSection("RebusRabbitMq").Bind(options))
            .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString), $"{nameof(RebusRabbitMqOptions)}.{nameof(RebusRabbitMqOptions.ConnectionString)} is required.");

        services.AddOptions<RebusOptions>()
            .Configure<IOptions<RebusRabbitMqOptions>>((options, rabbitMq) => options.UseRabbitMq(rabbitMq.Value));
    }
}
