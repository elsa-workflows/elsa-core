using Elsa.Common.Multitenancy;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Messages;
using Rebus.Pipeline;

namespace Elsa.ServiceBus.Rebus.Pipeline;

/// <summary>
/// Restores the tenant from a Rebus message header before the handler runs, matching MassTransit consume middleware.
/// An unknown tenant ID fails the message instead of falling back to the default tenant.
/// </summary>
internal class TenantIncomingStep(IServiceProvider services) : IIncomingStep
{
    /// <inheritdoc />
    public async Task Process(IncomingStepContext context, Func<Task> next)
    {
        var headers = context.Load<TransportMessage>().Headers;

        if (!headers.TryGetValue(HeaderNames.TenantId, out var tenantId) || string.IsNullOrEmpty(tenantId) || tenantId == Tenant.AgnosticTenantId)
        {
            await next();
            return;
        }

        var tenantFinder = services.GetService<ITenantFinder>();
        if (tenantFinder == null)
        {
            // Identity and Connections register ITenantAccessor without ITenantFinder when
            // Multitenancy is not enabled. Leave the ambient tenant unchanged.
            await next();
            return;
        }

        var tenant = await tenantFinder.FindByIdAsync(tenantId)
            ?? throw new InvalidOperationException("The Rebus message names a tenant that is not registered.");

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
