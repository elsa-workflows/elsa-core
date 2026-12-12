using Elsa.ServiceBus.Rebus.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// The shell's competing-consumer work bus: starts and stops its workers and disposes it. Drain pauses this bus only.
/// </summary>
/// <remarks>
/// <para>
/// <c>IWorkersApi.SetNumberOfWorkers</c> is synchronous, blocks until the desired count is reached (reducing it waits for
/// in-flight handlers) and has no cancellation token. Each call runs on the thread pool and is awaited with
/// <see cref="Task.WaitAsync(CancellationToken)"/>. If the token fires, the caller is cancelled but the call keeps running.
/// A later call first waits for it, so start, pause, resume and dispose never overlap. This type is the only place that
/// serializes them.
/// </para>
/// <para>
/// The bus is registered under <see cref="Key"/> and is created with zero workers (<c>startAutomatically: false</c>), so it
/// consumes nothing until <see cref="StartAsync"/> runs. A broadcast bus added later is a separate registration and is not
/// affected by pausing this one.
/// </para>
/// </remarks>
public class RebusWorkBus(IBus bus, IOptions<RebusOptions> options, ILogger<RebusWorkBus> logger)
{
    /// <summary>Key the work bus is registered under in <c>IBusRegistry</c>.</summary>
    public const string Key = "elsa-work";

    private readonly SemaphoreSlim _mutex = new(1, 1);
    private Task _inFlight = Task.CompletedTask;
    private bool _disposed;

    /// <summary>Starts consuming with <see cref="RebusOptions.NumberOfWorkers"/> workers. Also used to resume after a pause.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var count = options.Value.NumberOfWorkers;
        if (count < 1)
            throw new ArgumentOutOfRangeException(nameof(RebusOptions.NumberOfWorkers), count, $"{nameof(RebusOptions.NumberOfWorkers)} must be at least 1.");

        return SetNumberOfWorkersAsync(count, cancellationToken);
    }

    /// <summary>Stops consuming, waiting for in-flight handlers.</summary>
    public Task PauseAsync(CancellationToken cancellationToken) => SetNumberOfWorkersAsync(0, cancellationToken);

    /// <summary>
    /// Waits for any in-flight worker-count change, then disposes the bus. If the token fires during the wait, the caller
    /// is cancelled immediately and the bus is still disposed once the in-flight change has finished.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Do not pass the token to WaitAsync: a cancelled terminator must still enter and arrange disposal.
        await _mutex.WaitAsync(CancellationToken.None);
        try
        {
            if (_disposed)
                return;

            _disposed = true;

            try
            {
                await WaitForInFlightAsync(cancellationToken);
                bus.Dispose();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Caller returns immediately; dispose once, after the in-flight change finishes.
                _ = DisposeAfterInFlightAsync();
                throw;
            }
        }
        finally
        {
            _mutex.Release();
        }

        async Task DisposeAfterInFlightAsync()
        {
            try
            {
                await Task.WhenAny(_inFlight);
                bus.Dispose();
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to dispose the Rebus work bus after a cancelled stop");
            }
        }
    }

    private async Task SetNumberOfWorkersAsync(int numberOfWorkers, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await WaitForInFlightAsync(cancellationToken);
            var task = Task.Run(() => bus.Advanced.Workers.SetNumberOfWorkers(numberOfWorkers), CancellationToken.None);
            _inFlight = task;
            await task.WaitAsync(cancellationToken);
        }
        finally
        {
            _mutex.Release();
        }
    }

    // An earlier call that was abandoned (token fired) may have failed; its error was already reported to its caller.
    private async Task WaitForInFlightAsync(CancellationToken cancellationToken) =>
        await Task.WhenAny(_inFlight).WaitAsync(cancellationToken);
}
