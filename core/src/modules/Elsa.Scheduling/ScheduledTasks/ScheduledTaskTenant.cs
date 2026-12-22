using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Scheduling.Commands;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Scheduling.ScheduledTasks;

/// <summary>
/// Sends <see cref="RunScheduledTask"/> under the tenant that was ambient when the task was scheduled.
/// Timers are created under <see cref="ExecutionContext.SuppressFlow"/>, so the tenant must be restored
/// before the command pipeline runs (<c>TenantPropagatingMiddleware</c> reads the ambient tenant).
/// </summary>
internal static class ScheduledTaskTenant
{
    public static async Task SendAsync(IServiceProvider services, ITask task, Tenant? tenant, CancellationToken cancellationToken)
    {
        var commandSender = services.GetRequiredService<ICommandSender>();
        var tenantAccessor = services.GetService<ITenantAccessor>();

        if (tenantAccessor is null)
        {
            await commandSender.SendAsync(new RunScheduledTask(task), cancellationToken);
            return;
        }

        using (tenantAccessor.PushContext(tenant))
            await commandSender.SendAsync(new RunScheduledTask(task), cancellationToken);
    }
}
