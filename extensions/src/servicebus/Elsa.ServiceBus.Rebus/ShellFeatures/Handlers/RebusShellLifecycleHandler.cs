using CShells.Lifecycle;
using Elsa.ServiceBus.Rebus.Services;
using Microsoft.Extensions.Logging;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.ShellFeatures.Handlers;

/// <summary>
/// Starts the Rebus bus when a shell activates and stops it after drain, as a terminator.
/// </summary>
/// <remarks>
/// <para>
/// In CShells architecture, each shell has its own isolated service collection and provider.
/// Rebus's hosted service is registered in the shell's container, but only hosted services in the
/// root container are started by the application host. This handler starts the bus when the shell
/// activates and disposes it when the shell deactivates.
/// </para>
/// <para>
/// The bus starts in <see cref="LifecyclePhase.Start"/>, after the shell's tenants are active.
/// It stops as an <see cref="IShellTerminator"/> at the same Start 100 slot. CShells runs terminators
/// in mirror-reversed order (Start first, then Default), so the bus stops before
/// <c>ActivateShellTenants</c> deactivates tenants in the later Default phase. Drain handlers,
/// including the workflow drain and any late publish, finish first; terminators run after that,
/// while the shell's services are still available.
/// </para>
/// <para>
/// After the workflow drain has called <c>IQuiescenceSignal.BeginDrainAsync</c>, the drain orchestrator
/// pauses <c>IIngressSource</c> implementations before waiting for in-flight cycles.
/// <c>RebusReceiveIngressSource</c> sets the worker count to zero at that point so no new messages are
/// consumed. In-flight handlers still finish inside the worker-stop wait. The bus stays up for
/// publishes until this terminator disposes it. The terminator waits for any in-flight
/// <c>SetNumberOfWorkers</c> call before disposing, because dispose also stops workers.
/// </para>
/// </remarks>
[LifecycleOrder(LifecyclePhase.Start, 100)]
public class RebusShellLifecycleHandler(
    IBus bus,
    RebusWorkerCountController workers,
    ILogger<RebusShellLifecycleHandler> logger) : IShellInitializer, IShellTerminator
{
    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        // Resolving IBus (injected) creates the default bus and starts workers when AddRebus
        // is configured with startAutomatically: true.
        logger.LogInformation("Rebus bus ready for shell with {WorkerCount} worker(s)", workers.ConfiguredWorkerCount);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Stopping Rebus bus for shell");
            await workers.AwaitInFlightAsync(cancellationToken);
            bus.Dispose();
            logger.LogInformation("Rebus bus stopped successfully");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to stop Rebus bus for shell");
        }
    }
}
