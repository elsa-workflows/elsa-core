using Elsa.Extensions;
using Elsa.Features.Abstractions;
using Elsa.Features.Services;
using Elsa.Nats.Contracts;
using Elsa.Nats.Options;
using Elsa.Nats.Services;
using Elsa.Nats.Tasks;
using Elsa.Nats.UIHints;
using Elsa.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Nats.Features;

/// <summary>
/// Setup NATS features.
/// </summary>
public class NatsFeature : FeatureBase
{
    /// <inheritdoc />
    public NatsFeature(IModule module) : base(module)
    {
    }

    /// <summary>
    /// Set a callback to configure <see cref="NatsOptions"/>.
    /// </summary>
    public Action<NatsOptions> ConfigureOptions { get; set; } = _ => { };

    /// <inheritdoc />
    public override void Configure()
    {
        Module.AddActivitiesFrom<NatsFeature>();
    }

    /// <inheritdoc />
    public override void Apply()
    {
        Services
            .Configure(ConfigureOptions)
            .AddSingleton<INatsConnectionFactory, NatsConnectionFactory>()
            .AddSingleton<INatsSubscriberManager, NatsSubscriberManager>()
            .AddBackgroundTask<StartNatsSubscriptionsTask>()
            .AddRecurringTask<ReconcileNatsSubscriptionsTask>(TimeSpan.FromMinutes(1))
            .AddScoped<IPropertyUIHandler, NatsConnectionDropdownOptionsProvider>()
            .AddHandlersFrom<NatsFeature>();
    }
}
