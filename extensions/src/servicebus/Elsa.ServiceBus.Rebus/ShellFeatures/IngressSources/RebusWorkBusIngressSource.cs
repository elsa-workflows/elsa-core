using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.Logging;

namespace Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;

/// <summary>
/// Pauses receiving on the Rebus work bus during workflow drain by setting its worker count to zero, and restores the
/// configured count on resume, without disposing the bus. Publishes can continue until <c>RebusShellLifecycleHandler</c>
/// stops the bus as a terminator.
/// </summary>
/// <remarks>
/// <para>
/// Rebus consumers do not consult <c>IQuiescenceSignal.IsAcceptingNewWork</c>, so this source implements
/// <see cref="IIngressSource"/> directly. <see cref="PauseAsync"/> sets the worker count to zero, which stops receiving and
/// waits for in-flight handlers (Rebus 8.11.0, <c>RebusBus.SetNumberOfWorkers</c> / <c>RemoveWorkers</c>, then
/// <c>IWorker.Stop</c> / <c>Dispose</c>, up to <c>Options.WorkerShutdownTimeout</c>, default 1 minute).
/// <see cref="ResumeAsync"/> restores <c>RebusOptions.NumberOfWorkers</c>. Only the work bus is paused; any other bus in the
/// shell, such as a per-node broadcast bus, keeps receiving. Only shutdown drain calls <see cref="PauseAsync"/>
/// (<c>DrainOrchestrator</c> is the sole caller). Administrative pause is not wired.
/// </para>
/// <para>
/// <see cref="PauseTimeout"/> is <see cref="TimeSpan.MaxValue"/>. The drain orchestrator treats zero or negative values as
/// "use <c>GracefulShutdownOptions.IngressPauseTimeout</c>" (default 5 seconds), and caps a larger value at the remaining
/// drain deadline, so the drain budget is the effective limit. If the pause token fires while workers are still stopping, the
/// wait is abandoned, <see cref="CurrentState"/> becomes <c>PauseFailed</c> (never <c>Paused</c>) and the exception is
/// rethrown so the orchestrator records <c>PauseFailed</c>. The worker-count change itself keeps running; <see cref="RebusWorkBus"/>
/// makes resume and the terminator wait for it.
/// </para>
/// </remarks>
public class RebusWorkBusIngressSource(RebusWorkBus workBus, ILogger<RebusWorkBusIngressSource> logger) : IIngressSource
{
    private int _state = (int)IngressSourceState.Running;

    /// <inheritdoc />
    public string Name => "rebus.work";

    /// <inheritdoc />
    public TimeSpan PauseTimeout => TimeSpan.MaxValue;

    /// <inheritdoc />
    public IngressSourceState CurrentState => (IngressSourceState)Volatile.Read(ref _state);

    /// <inheritdoc />
    public async ValueTask PauseAsync(CancellationToken cancellationToken)
    {
        if (CurrentState == IngressSourceState.Paused)
            return;

        Volatile.Write(ref _state, (int)IngressSourceState.Pausing);

        try
        {
            await workBus.PauseAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _state, (int)IngressSourceState.PauseFailed);
            logger.LogError(ex, "Failed to pause the Rebus work bus during drain");
            throw;
        }

        Volatile.Write(ref _state, (int)IngressSourceState.Paused);
    }

    /// <inheritdoc />
    public async ValueTask ResumeAsync(CancellationToken cancellationToken)
    {
        if (CurrentState == IngressSourceState.Running)
            return;

        Volatile.Write(ref _state, (int)IngressSourceState.Resuming);

        try
        {
            await workBus.StartAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _state, (int)IngressSourceState.ResumeFailed);
            logger.LogError(ex, "Failed to resume the Rebus work bus after drain");
            throw;
        }

        Volatile.Write(ref _state, (int)IngressSourceState.Running);
    }
}
