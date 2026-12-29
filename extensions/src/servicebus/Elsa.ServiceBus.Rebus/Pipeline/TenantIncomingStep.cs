using Elsa.Common.Multitenancy;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Messages;
using Rebus.Pipeline;

namespace Elsa.ServiceBus.Rebus.Pipeline;

/// <summary>
/// Restores the tenant from a Rebus message header before the handler runs, matching MassTransit consume middleware.
/// An unknown tenant ID still continues: the lookup result is pushed as-is (null when not found).
/// </summary>
internal class TenantIncomingStep(IServiceProvider services) : IIncomingStep
{
    /// <inheritdoc />
    public async Task Process(IncomingStepContext context, Func<Task> next)
    {
        var headers = context.Load<TransportMessage>().Headers;

        if (!headers.TryGetValue(HeaderNames.TenantId, out var tenantId) || string.IsNullOrEmpty(tenantId))
        {
            await next();
            return;
        }

        var tenantFinder = services.GetService<ITenantFinder>();
        var tenant = tenantFinder != null
            ? await tenantFinder.FindByIdAsync(tenantId)
            : new Tenant { Id = tenantId, Name = tenantId };

        var tenantScopeFactory = services.GetService<ITenantScopeFactory>();
        if (tenantScopeFactory != null)
        {
            await using var scope = tenantScopeFactory.CreateScope(tenant);
            await next();
            return;
        }

        var tenantAccessor = services.GetService<ITenantAccessor>();
        if (tenantAccessor != null)
        {
            using (tenantAccessor.PushContext(tenant))
                await next();
            return;
        }

        await next();
    }
}
