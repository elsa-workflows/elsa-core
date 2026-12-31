using Elsa.Common.Multitenancy;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Config;
using Rebus.Pipeline;
using Rebus.Pipeline.Receive;
using Rebus.Pipeline.Send;

namespace Elsa.ServiceBus.Rebus.Pipeline;

/// <summary>
/// Adds the tenant outgoing and incoming pipeline steps when an <see cref="ITenantAccessor"/> is registered.
/// Used by both the work bus and the broadcast bus so every Rebus-carried message carries the tenant.
/// </summary>
internal static class TenantPipelineConfiguration
{
    /// <summary>
    /// Decorates the Rebus pipeline with tenant send and consume steps when tenancy services are present.
    /// </summary>
    public static void Configure(OptionsConfigurer options, IServiceProvider services)
    {
        var tenantAccessor = services.GetService<ITenantAccessor>();
        if (tenantAccessor == null)
            return;

        options.Decorate<IPipeline>(context =>
        {
            var pipeline = context.Get<IPipeline>();
            return new PipelineStepInjector(pipeline)
                .OnSend(new TenantOutgoingStep(tenantAccessor), PipelineRelativePosition.Before, typeof(SerializeOutgoingMessageStep))
                .OnReceive(new TenantIncomingStep(services), PipelineRelativePosition.Before, typeof(DispatchIncomingMessageStep));
        });
    }
}
