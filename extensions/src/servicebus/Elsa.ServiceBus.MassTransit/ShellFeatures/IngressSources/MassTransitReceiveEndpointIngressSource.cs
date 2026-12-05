using System.Collections.Generic;
using Elsa.Workflows.Runtime;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace Elsa.ServiceBus.MassTransit.ShellFeatures.IngressSources;

/// <summary>
/// Stops MassTransit receive endpoints when the workflow runtime drains or pauses, and starts them again on resume,
/// without stopping the bus. Publishes can continue until <c>MassTransitShellLifecycleHandler</c> stops the bus as a terminator.
/// </summary>
/// <remarks>
/// <para>
/// MassTransit consumers do not consult <c>IQuiescenceSignal.IsAcceptingNewWork</c>. This source therefore implements
/// <see cref="IIngressSource"/> directly rather than <c>PassiveIngressSource</c>: <see cref="PauseAsync"/> stops each
/// connected <see cref="IReceiveEndpoint"/> (the same method <c>IReceiveEndpointCollection.StopEndpoints</c> uses),
/// and <see cref="ResumeAsync"/> starts them again. The collection itself is not in the container; this type is also
/// an <see cref="IReceiveEndpointObserver"/> so MassTransit can connect it at bus create and <c>Ready</c> can record
/// each endpoint.
/// </para>
/// <para>
/// <see cref="IReceiveEndpoint.Stop"/> waits for in-flight consumers to finish inside <c>Consume</c> before completing.
/// New messages remain on the broker for redelivery. Failures are logged and do not throw, so drain can continue.
/// An endpoint that becomes ready while this source is already paused is stopped immediately from <see cref="Ready"/>.
/// </para>
/// <para>
/// <see cref="PauseTimeout"/> is a large positive value, not <see cref="TimeSpan.Zero"/>. The drain orchestrator treats
/// zero (or negative) as "defer to <c>GracefulShutdownOptions.IngressPauseTimeout</c>" — default 5 seconds — and never
/// as "no limit" or "don't wait" (DrainOrchestrator.cs:235-243). Cancelling <c>Stop</c> at that 5-second default would
/// leave the endpoint still receiving while in-flight <c>Consume</c> work continued, admitting new messages during the
/// rest of drain. The large override is then capped at the remaining overall drain deadline (default 30 seconds).
/// </para>
/// </remarks>
public class MassTransitReceiveEndpointIngressSource(ILogger<MassTransitReceiveEndpointIngressSource> logger) : IIngressSource, IReceiveEndpointObserver
{
    /// <summary>Stable ingress-source name used by the drain orchestrator and admin status.</summary>
    public const string SourceName = "masstransit.receive";

    /// <summary>
    /// Per-source pause window that exceeds the default 5-second <c>IngressPauseTimeout</c> so <c>IReceiveEndpoint.Stop</c>
    /// can wait for in-flight consumes; the orchestrator still caps this at the remaining drain deadline.
    /// </summary>
    public static readonly TimeSpan DefaultPauseTimeout = TimeSpan.MaxValue;

    private readonly object _gate = new();
    private readonly List<IReceiveEndpoint> _endpoints = [];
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

            List<IReceiveEndpoint> endpoints;
            lock (_gate)
                endpoints = [.._endpoints];

            var failed = false;
            foreach (var endpoint in endpoints)
            {
                try
                {
                    await endpoint.Stop(cancellationToken);
                }
                catch (Exception ex)
                {
                    failed = true;
                    logger.LogError(ex, "Failed to stop MassTransit receive endpoint {InputAddress} during drain", endpoint.InputAddress);
                }
            }

            Volatile.Write(ref _state, failed ? (int)IngressSourceState.PauseFailed : (int)IngressSourceState.Paused);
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

            List<IReceiveEndpoint> endpoints;
            lock (_gate)
                endpoints = [.._endpoints];

            var failed = false;
            foreach (var endpoint in endpoints)
            {
                try
                {
                    var handle = endpoint.Start(cancellationToken);
                    await handle.Ready.WaitAsync(cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    // Already started — ResumeAsync restarts every known endpoint, including any that were never stopped.
                }
                catch (Exception ex)
                {
                    failed = true;
                    logger.LogError(ex, "Failed to start MassTransit receive endpoint {InputAddress} after drain", endpoint.InputAddress);
                }
            }

            Volatile.Write(ref _state, failed ? (int)IngressSourceState.ResumeFailed : (int)IngressSourceState.Running);
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <inheritdoc />
    public async Task Ready(ReceiveEndpointReady ready)
    {
        var endpoint = ready.ReceiveEndpoint;
        if (endpoint is null)
            return;

        lock (_gate)
        {
            if (!_endpoints.Contains(endpoint))
                _endpoints.Add(endpoint);
        }

        await _mutex.WaitAsync();
        try
        {
            if (CurrentState is not (IngressSourceState.Paused or IngressSourceState.Pausing))
                return;

            try
            {
                await endpoint.Stop();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to stop MassTransit receive endpoint {InputAddress} that became ready while paused", endpoint.InputAddress);
            }
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <inheritdoc />
    public Task Stopping(ReceiveEndpointStopping stopping) => Task.CompletedTask;

    /// <inheritdoc />
    public Task Completed(ReceiveEndpointCompleted completed) => Task.CompletedTask;

    /// <inheritdoc />
    public Task Faulted(ReceiveEndpointFaulted faulted) => Task.CompletedTask;
}
