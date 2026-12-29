using Elsa.Common.Multitenancy;
using Rebus.Messages;
using Rebus.Pipeline;

namespace Elsa.ServiceBus.Rebus.Pipeline;

/// <summary>
/// Copies the ambient tenant onto outgoing Rebus messages, matching the MassTransit send/publish filters.
/// The default tenant (empty ID) does not receive a header.
/// </summary>
internal class TenantOutgoingStep(ITenantAccessor tenantAccessor) : IOutgoingStep
{
    /// <inheritdoc />
    public Task Process(OutgoingStepContext context, Func<Task> next)
    {
        var tenantId = tenantAccessor.TenantId;

        if (!string.IsNullOrEmpty(tenantId))
        {
            var message = context.Load<Message>();
            message.Headers[HeaderNames.TenantId] = tenantId;
        }

        return next();
    }
}
