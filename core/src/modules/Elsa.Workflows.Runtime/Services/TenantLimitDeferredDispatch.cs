using Elsa.Mediator;
using Elsa.Mediator.Contracts;
using Elsa.Mediator.Models;
using Elsa.Tenants.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime;

/// <summary>
/// Preserves one accepted unit of work that was rejected at the tenant concurrency limit by re-queuing it
/// in the background after a short delay, instead of holding the current worker (or an instance lock)
/// waiting or replaying a larger fan-out that partially succeeded. The deferred command counts as queued
/// again (bypassing the queue-depth cap: it was already accepted) so its pickup releases a slot it owns.
/// </summary>
internal static class TenantLimitDeferredDispatch
{
    private static readonly TimeSpan RequeueDelay = TimeSpan.FromSeconds(5);

    public static void Defer<TCommand>(
        TCommand command,
        string tenantId,
        IServiceScopeFactory serviceScopeFactory,
        ITenantExecutionTracker tenantExecutionTracker,
        ILogger logger,
        TimeProvider timeProvider) where TCommand : ICommand<Unit>
    {
        tenantExecutionTracker.TryAcquireQueueSlot(tenantId, null);
        _ = RequeueAsync(command, tenantId, serviceScopeFactory, tenantExecutionTracker, logger, timeProvider);
    }

    private static async Task RequeueAsync<TCommand>(
        TCommand command,
        string tenantId,
        IServiceScopeFactory serviceScopeFactory,
        ITenantExecutionTracker tenantExecutionTracker,
        ILogger logger,
        TimeProvider timeProvider) where TCommand : ICommand<Unit>
    {
        try
        {
            await Task.Delay(RequeueDelay, timeProvider);
            using var scope = serviceScopeFactory.CreateScope();
            var commandSender = scope.ServiceProvider.GetRequiredService<ICommandSender>();
            await commandSender.SendAsync(command, CommandStrategy.Background, TenantHeaders.CreateHeaders(tenantId), CancellationToken.None);
        }
        catch (Exception e)
        {
            tenantExecutionTracker.ReleaseQueueSlot(tenantId);
            logger.LogError(e, "Failed to re-queue work deferred by the tenant concurrency limit for tenant {TenantId}; the deferred {CommandType} is lost", tenantId, typeof(TCommand).Name);
        }
    }
}