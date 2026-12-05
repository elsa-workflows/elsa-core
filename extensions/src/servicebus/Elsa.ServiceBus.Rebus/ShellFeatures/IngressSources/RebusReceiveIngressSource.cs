using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Microsoft.Extensions.Logging;

namespace Elsa.ServiceBus.Rebus.ShellFeatures.IngressSources;

/// <summary>
/// Pauses Rebus receiving during workflow drain by setting the worker count to zero, and restores the configured
/// count on resume, without disposing the bus. Publishes can continue until <c>RebusShellLifecycleHandler</c> stops
/// the bus as a terminator.
/// </summary>
/// <remarks>
/// <para>
/// Rebus consumers do not consult <c>IQuiescenceSignal.IsAcceptingNewWork</c>. This source implements
/// <see cref="IIngressSource"/> directly: <see cref="PauseAsync"/> calls
/// <c>IWorkersApi.SetNumberOfWorkers(0)</c>, which stops receiving and waits for in-flight handlers (Rebus 8.11.0,
/// <c>RebusBus.SetNumberOfWorkers</c> / <c>RemoveWorkers</c>, then <c>IWorker.Stop</c> / <c>Dispose</c>, up to
/// <c>Options.WorkerShutdownTimeout</c>, default 1 minute). <see cref="ResumeAsync"/> restores
/// <c>RebusOptions.NumberOfWorkers</c>. Only shutdown drain calls <see cref="PauseAsync"/>
/// (<c>DrainOrchestrator</c> is the sole caller). Administrative pause is not wired.
/// </para>
/// <para>
/// <see cref="PauseTimeout"/> is a large positive value, not <see cref="TimeSpan.Zero"/>. The drain orchestrator
/// treats zero or negative (including <c>Timeout.InfiniteTimeSpan</c>, which is -1 ms) as "defer to
/// <c>GracefulShutdownOptions.IngressPauseTimeout</c>" — default 5 seconds — (DrainOrchestrator.cs:235-243).
/// The large override is capped at the remaining overall drain deadline. If the pause token fires while
/// <c>SetNumberOfWorkers</c> is still running, the wait is abandoned, <see cref="CurrentState"/> becomes
/// <c>PauseFailed</c> (never <c>Paused</c>), and the exception is rethrown so the orchestrator records
/// <c>PauseFailed</c>. The SetNumberOfWorkers call itself keeps running; resume and the terminator wait for it
/// before starting another worker-count change or disposing the bus.
/// </para>
/// </remarks>
public class RebusReceiveIngressSource(
    RebusWorkerCountController workers,
    ILogger<RebusReceiveIngressSource> logger) : IIngressSource
{
    /// <summary>Stable ingress-source name used by the drain orchestrator and admin status.</summary>
    public const string SourceName = "rebus.receive";

    /// <summary>
    /// Per-source pause window that exceeds the default 5-second <c>IngressPauseTimeout</c> so worker stop can wait
    /// for in-flight handlers; the orchestrator still caps this at the remaining drain deadline.
    /// </summary>
    public static readonly TimeSpan DefaultPauseTimeout = TimeSpan.MaxValue;

    private readonly SemaphoreSlim _mutex = new(1, 1);
    private int _state = (int)IngressSourceState.Running;

    /// <inheritdoc />
    public string Name => SourceName;

    /// <inheritdoc />
    public TimeSpan PauseTimeout => DefaultPauseTimeout;

    /// <inheritdoc />
    public IngressSourceState CurrentState => (IngressSourceState)Volatile.Read(ref _state);

    /// <inheritdoc />
    public async ValueTask PauseAsync(CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            if (CurrentState == IngressSourceState.Paused)
                return;

            Volatile.Write(ref _state, (int)IngressSourceState.Pausing);

            try
            {
                await workers.SetNumberOfWorkersAsync(0, cancellationToken);
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _state, (int)IngressSourceState.PauseFailed);
                logger.LogError(ex, "Failed to pause Rebus receiving during drain");
                throw;
            }

            Volatile.Write(ref _state, (int)IngressSourceState.Paused);
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask ResumeAsync(CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            if (CurrentState == IngressSourceState.Running)
                return;

            Volatile.Write(ref _state, (int)IngressSourceState.Resuming);

            try
            {
                await workers.SetNumberOfWorkersAsync(workers.ConfiguredWorkerCount, cancellationToken);
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _state, (int)IngressSourceState.ResumeFailed);
                logger.LogError(ex, "Failed to resume Rebus receiving after drain");
                throw;
            }

            Volatile.Write(ref _state, (int)IngressSourceState.Running);
        }
        finally
        {
            _mutex.Release();
        }
    }
}
