using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Services;
using Microsoft.Extensions.Logging;

namespace Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;

/// <summary>
/// Starts the Rebus work bus when a shell activates and stops it after drain, as a terminator.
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
/// </remarks>
[LifecycleOrder(LifecyclePhase.Start, 100)]
public class RebusShellLifecycleHandler(RebusWorkBus workBus, ILogger<RebusShellLifecycleHandler> logger) : IShellInitializer, IShellTerminator
{
    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await workBus.StartAsync(cancellationToken);
        logger.LogInformation("Rebus work bus started");
    }

    /// <inheritdoc />
    public async Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Stopping Rebus work bus for shell");
            await workBus.StopAsync(cancellationToken);
            logger.LogInformation("Rebus work bus stopped successfully");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("Rebus work bus stop was cancelled; the bus will be disposed after in-flight work finishes");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to stop Rebus work bus for shell");
        }
    }
}
