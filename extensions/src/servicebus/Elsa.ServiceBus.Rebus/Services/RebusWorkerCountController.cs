using Elsa.ServiceBus.Rebus.Options;
using Microsoft.Extensions.Options;
using Rebus.Bus.Advanced;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Serializes <see cref="IWorkersApi.SetNumberOfWorkers"/> calls. That API is synchronous, blocks until the
/// desired count is reached (including waiting for in-flight handlers when reducing to zero), and has no
/// cancellation token. Each call is run on the thread pool and awaited with <see cref="Task.WaitAsync(System.Threading.CancellationToken)"/>.
/// If the token fires, the wait is abandoned and the caller is cancelled, but the SetNumberOfWorkers call keeps
/// running. A later call waits for that in-flight work before starting another, so pause, resume, and dispose
/// never overlap.
/// </summary>
public class RebusWorkerCountController(IWorkersApi workers, IOptions<RebusOptions> options)
{
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private Task _inFlight = Task.CompletedTask;

    /// <summary>Worker count from <see cref="RebusOptions"/>, used when resuming receive.</summary>
    public int ConfiguredWorkerCount => options.Value.NumberOfWorkers;

    /// <summary>
    /// Sets the worker count, waiting first for any earlier <c>SetNumberOfWorkers</c> call to finish.
    /// </summary>
    public async Task SetNumberOfWorkersAsync(int numberOfWorkers, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            await _inFlight;
            var task = Task.Run(() => workers.SetNumberOfWorkers(numberOfWorkers));
            _inFlight = task;
            await task.WaitAsync(cancellationToken);
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>
    /// Waits for any in-flight <c>SetNumberOfWorkers</c> call to finish so a later dispose or resume does not overlap it.
    /// </summary>
    public async Task AwaitInFlightAsync(CancellationToken cancellationToken = default)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            await _inFlight;
        }
        finally
        {
            _mutex.Release();
        }
    }
}
