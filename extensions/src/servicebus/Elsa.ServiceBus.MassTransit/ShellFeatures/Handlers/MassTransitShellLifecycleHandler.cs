using CShells.Lifecycle;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Elsa.ServiceBus.MassTransit.ShellFeatures.Handlers;

/// <summary>
/// Handles MassTransit bus lifecycle when a shell is activated or deactivated.
/// </summary>
/// <remarks>
/// <para>
/// In CShells architecture, each shell has its own isolated service collection and provider.
/// MassTransit's hosted service (which normally starts the bus) is registered in the shell's
/// container, but only hosted services in the root container are started by the application host.
/// </para>
/// <para>
/// This handler bridges that gap by manually starting the bus when the shell activates
/// and stopping it when the shell deactivates, providing proper lifecycle management
/// for shell-scoped MassTransit instances.
/// </para>
/// <para>
/// The bus starts in <see cref="LifecyclePhase.Start"/>, after the shell's tenants are active, so consumers never
/// receive messages for tenants that are not active yet. The bus and Quartz are independent, so the tie and the
/// registration order are not intentional.
/// </para>
/// <para>
/// It stops as an <see cref="IShellTerminator"/> at the same Start 100 slot. CShells runs terminators in
/// mirror-reversed order (Start first, then Default, descending order within a phase), so the bus stops before
/// <c>ActivateShellTenants</c> deactivates tenants in the later Default phase. Drain handlers, including the
/// workflow drain and any late publish, finish first; terminators run after that, while the shell's services
/// are still available.
/// </para>
/// <para>
/// After the workflow drain has called <c>IQuiescenceSignal.BeginDrainAsync</c>, the drain orchestrator pauses
/// <c>IIngressSource</c> implementations before waiting for in-flight cycles. MassTransit consumers do not consult
/// <c>IsAcceptingNewWork</c>, so <c>MassTransitReceiveEndpointIngressSource</c> stops the receive endpoints at that
/// point and no new messages are consumed. In-flight consumes still finish inside <c>Consume</c> (the message is
/// not acked until that work finishes). The bus stays up for publishes until this terminator stops it.
/// </para>
/// </remarks>
[LifecycleOrder(LifecyclePhase.Start, 100)]
public class MassTransitShellLifecycleHandler(IBus bus, ILogger<MassTransitShellLifecycleHandler> logger) : IShellInitializer, IShellTerminator
{
    private readonly IBusControl _busControl = (IBusControl)bus;

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Starting MassTransit bus for shell");
            await _busControl.StartAsync(cancellationToken);
            logger.LogInformation("MassTransit bus started successfully");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to start MassTransit bus for shell");
            throw;
        }
    }

    /// <inheritdoc />
    public async Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Stopping MassTransit bus for shell");
            await _busControl.StopAsync(cancellationToken);
            logger.LogInformation("MassTransit bus stopped successfully");
        }
        catch (Exception ex)
        {
            // Log but don't throw during shutdown to allow other cleanup to proceed
            logger.LogError(ex, "Failed to stop MassTransit bus for shell");
        }
    }
}
