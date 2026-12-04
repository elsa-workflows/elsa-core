using Elsa.Common.Multitenancy;
using Rebus.Messages;
using Rebus.Pipeline;

namespace Elsa.Dispatch.Rebus.Spike;

/// <summary>
/// Copies the ambient Elsa tenant onto outgoing Rebus headers so consumers can restore it.
/// </summary>
internal sealed class TenantOutgoingStep(ITenantAccessor tenantAccessor) : IOutgoingStep
{
    public Task Process(OutgoingStepContext context, Func<Task> next)
    {
        var message = context.Load<Message>();
        foreach (var pair in TenantHeaderScope.OutgoingHeaders(tenantAccessor))
            message.Headers[pair.Key] = pair.Value;

        return next();
    }
}

/// <summary>
/// Restores <see cref="ITenantAccessor"/> from the incoming TenantId header for the handler duration.
/// Unknown tenants fail fast via <see cref="UnknownTenantException"/>.
/// Apply happens after Resolve so PushContext lands on the same ExecutionContext as the handler.
/// </summary>
internal sealed class TenantIncomingStep(TenantHeaderScope tenants) : IIncomingStep
{
    public async Task Process(IncomingStepContext context, Func<Task> next)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in context.Load<TransportMessage>().Headers)
            headers[pair.Key] = pair.Value;

        if (context.Load<Message>() is { } logical)
        {
            foreach (var pair in logical.Headers)
                headers[pair.Key] = pair.Value;
        }

        var tenant = await tenants.ResolveAsync(headers).ConfigureAwait(false);
        using var _ = tenants.Apply(tenant);
        await next().ConfigureAwait(false);
    }
}
