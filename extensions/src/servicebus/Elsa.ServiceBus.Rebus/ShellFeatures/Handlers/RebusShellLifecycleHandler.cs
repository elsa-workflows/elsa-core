using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Services;
using Microsoft.Extensions.Logging;

namespace Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;

/// <summary>
/// Starts the Rebus work bus and broadcast bus when a shell activates and stops them after drain, as a terminator.
/// </summary>
/// <remarks>
/// <para>
/// In CShells architecture, each shell has its own isolated service collection and provider, and the host only starts hosted
/// services in the root container. The work bus is therefore registered without auto-start (it is created with zero workers
/// and consumes nothing), and this handler starts it explicitly through <see cref="RebusWorkBus"/>, the same path used to
/// resume after a pause. Nothing is consumed before <see cref="InitializeAsync"/> runs, even if the bus is created earlier
/// because something resolved it.
/// </para>
/// <para>
/// The bus starts in <see cref="LifecyclePhase.Start"/> and stops as an <see cref="IShellTerminator"/> at the same Start 100
/// slot. CShells runs terminators in mirror-reversed order (Start first, then Default), so the bus stops before
/// <c>ActivateShellTenants</c> deactivates tenants in the later Default phase. Drain handlers, including the workflow drain
/// and any late publish, finish first; terminators run after that, while the shell's services are still available.
/// </para>
/// <para>
/// After the workflow drain has called <c>IQuiescenceSignal.BeginDrainAsync</c>, the drain orchestrator pauses
/// <c>IIngressSource</c> implementations before waiting for in-flight cycles. <c>RebusWorkBusIngressSource</c> sets the worker
/// count to zero at that point so no new messages are consumed. In-flight handlers still finish inside the worker-stop wait.
/// The bus stays up for publishes until this terminator disposes it, after any in-flight worker-count change has finished.
/// The injected <c>IBus</c> from Rebus.ServiceProvider ignores <c>Dispose</c>, so <see cref="RebusWorkBus"/> holds and
/// disposes the underlying bus.
/// </para>
/// <para>
/// The broadcast bus is owned by <see cref="RebusBroadcastBus"/> and started and stopped through the same two methods. It is not
/// an ingress source, so pausing the work bus at drain start leaves it receiving. It starts first, so work handlers can publish
/// broadcasts from the moment the work bus consumes, and stops after the work bus, so handlers that are still finishing on the
/// work bus can still publish.
/// </para>
/// <para>
/// That ordering holds when the terminator runs to completion. When the stop token has already fired, the work bus stop returns at
/// once and disposes later, and the broadcast bus stop, which gets the same token, also returns at once and disposes its bus in
/// the background. A work handler that is still finishing may then find the broadcast bus gone and fail to publish; redelivery of
/// its message covers that.
/// </para>
/// </remarks>
[LifecycleOrder(LifecyclePhase.Start, 100)]
public class RebusShellLifecycleHandler(RebusWorkBus workBus, RebusBroadcastBus broadcastBus, ILogger<RebusShellLifecycleHandler> logger) : IShellInitializer, IShellTerminator
{
    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await broadcastBus.StartAsync(cancellationToken);
        logger.LogInformation("Rebus broadcast bus started");

        await workBus.StartAsync(cancellationToken);
        logger.LogInformation("Rebus work bus started");
    }

    /// <inheritdoc />
    public async Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync("work", workBus.StopAsync, cancellationToken);
        await StopAsync("broadcast", broadcastBus.StopAsync, cancellationToken);
    }

    private async Task StopAsync(string name, Func<CancellationToken, Task> stop, CancellationToken cancellationToken)
    {
        try
        {
            logger.LogInformation("Stopping Rebus {BusName} bus for shell", name);
            await stop(cancellationToken);
            logger.LogInformation("Rebus {BusName} bus stopped successfully", name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Rebus {BusName} bus stop was cancelled; the bus will be disposed after in-flight work finishes", name);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to stop Rebus {BusName} bus for shell", name);
        }
    }
}
