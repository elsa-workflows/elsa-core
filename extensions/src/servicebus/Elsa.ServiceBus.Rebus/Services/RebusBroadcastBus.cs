using Elsa.ServiceBus.Rebus.Options;
using Elsa.ServiceBus.Rebus.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rebus.Bus;
using Rebus.Config;
using Rebus.Retry;
using Rebus.Retry.Simple;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// The shell's per-instance broadcast bus: every running instance of the shell has its own queue and receives every
/// broadcast. It is separate from the work bus, so pausing the work bus during drain does not pause it.
/// </summary>
/// <remarks>
/// <para>
/// The bus is created in <see cref="StartAsync"/> and unsubscribed and disposed in <see cref="StopAsync"/>, both called by
/// <c>RebusShellLifecycleHandler</c>. It is not registered with Rebus.ServiceProvider: a bus that is not the default one is
/// created by a hosted service, and shells do not start hosted services. The bus returned by <c>Start</c> is disposed here,
/// since an injected <c>IBus</c> ignores <c>Dispose</c>.
/// </para>
/// <para>
/// Broadcasts are published to a topic that carries the prefix and shell id, and each instance binds its queue to the topics
/// of the message types registered with <c>AddRebusBroadcastHandler</c>. Delivery is at-least-once, and a broadcast sent while
/// an instance is not running is not delivered to it.
/// </para>
/// <para>
/// A broadcast that still fails after <see cref="RebusOptions.MaxDeliveryAttempts"/> is logged and dropped. It is not moved to
/// the shell's error queue: its source queue belongs to one instance and goes away with it, so it could not be replayed to
/// that instance. Handlers must therefore be idempotent, and must treat a failure as lost for this instance. Work that cannot
/// be lost belongs on the work bus, whose error queue can be replayed.
/// </para>
/// </remarks>
public class RebusBroadcastBus(string shellId, IServiceProvider provider, IOptions<RebusOptions> options, ILogger<RebusBroadcastBus> logger)
{
    private readonly object _gate = new();
    private volatile IBus? _bus;
    private bool _started;
    private bool _stopped;

    /// <summary>Creates the bus, starts it and subscribes it to the registered broadcast message types.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var rebusOptions = options.Value;
        var configureTransport = rebusOptions.ConfigureBroadcastTransport
                                 ?? throw new InvalidOperationException(
                                     $"No Rebus broadcast transport is configured. Set {nameof(RebusOptions)}.{nameof(RebusOptions.ConfigureBroadcastTransport)} to configure RabbitMQ, Azure Service Bus or, for tests, the in-memory transport.");

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopped, this);
            if (_started)
                throw new InvalidOperationException("The Rebus broadcast bus has already been started.");

            _started = true;
        }

        var queue = rebusOptions.ResolveBroadcastQueueName(shellId);

        // Start blocks while the transport declares its queue, so keep it off the caller's thread.
        var bus = await Task.Run(() => Configure.With(new BroadcastHandlerActivator(provider))
            .Transport(t => configureTransport(t, queue))
            .Options(o =>
            {
                o.RetryStrategy(maxDeliveryAttempts: rebusOptions.MaxDeliveryAttempts);
                o.Register<IErrorHandler>(_ => new LogAndDropErrorHandler(logger, rebusOptions.MaxDeliveryAttempts));
                TenantPipelineConfiguration.Configure(o, provider);
            })
            .Start(), CancellationToken.None);

        try
        {
            foreach (var topic in GetBroadcastTopics(rebusOptions))
                await bus.Advanced.Topics.Subscribe(topic);
        }
        catch
        {
            // Some topics may already be subscribed: leave none behind.
            await CleanUpAfterFailedStartAsync(bus, cancellationToken);
            throw;
        }

        lock (_gate)
        {
            if (!_stopped)
            {
                _bus = bus;
                return;
            }
        }

        // Stopped while starting: the bus was never stored, so StopAsync could not unsubscribe it.
        await CleanUpAfterFailedStartAsync(bus, cancellationToken);
        throw new ObjectDisposedException(GetType().Name);
    }

    /// <summary>Whether the bus has started and has not yet stopped, so <see cref="PublishAsync"/> can publish.</summary>
    public bool IsRunning => _bus is not null;

    /// <summary>Publishes <paramref name="message"/> to every running instance of this shell, including this one.</summary>
    public Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default) where TMessage : notnull
    {
        var bus = _bus ?? throw new InvalidOperationException("The Rebus broadcast bus is not running.");
        var topic = options.Value.ResolveBroadcastTopic(typeof(TMessage), shellId);
        return bus.Advanced.Topics.Publish(topic, message).WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Unsubscribes from the same topics <see cref="StartAsync"/> subscribed to, then disposes the bus, which waits for
    /// in-flight handlers. If the token fires first, the caller is cancelled immediately and unsubscribing and disposing still
    /// finish in the background. A failed unsubscribe is logged and does not fail the stop.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        IBus? bus;
        lock (_gate)
        {
            _stopped = true;
            bus = _bus;
            _bus = null;
        }

        if (bus is null)
            return;

        await UnsubscribeAndDisposeAsync(bus, cancellationToken);
    }

    /// <summary>
    /// Unsubscribes and disposes <paramref name="bus"/>, waiting for in-flight handlers. If the token fires first, this throws
    /// <see cref="OperationCanceledException"/> at once and the work still finishes in the background.
    /// </summary>
    private async Task UnsubscribeAndDisposeAsync(IBus bus, CancellationToken cancellationToken)
    {
        var stop = Task.Run(async () =>
        {
            await UnsubscribeBestEffortAsync(bus);
            bus.Dispose();
        }, CancellationToken.None);
        try
        {
            await stop.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = LogFailureAsync(stop);
            throw;
        }
    }

    /// <summary>
    /// Cleans up a bus that was never stored, bounded by the token the same way <see cref="StopAsync"/> is. It never throws, so the
    /// failure that led here is the one the caller sees. If the token fires first, cleanup finishes in the background.
    /// </summary>
    private async Task CleanUpAfterFailedStartAsync(IBus bus, CancellationToken cancellationToken)
    {
        try
        {
            await UnsubscribeAndDisposeAsync(bus, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller stopped waiting. UnsubscribeAndDisposeAsync already logs a failure of the remaining cleanup.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to clean up the Rebus broadcast bus after a failed start");
        }
    }

    /// <summary>The topics <see cref="StartAsync"/> subscribes to and <see cref="StopAsync"/> unsubscribes from.</summary>
    private IEnumerable<string> GetBroadcastTopics(RebusOptions rebusOptions) =>
        provider.GetServices<BroadcastSubscription>().Select(x => x.MessageType).Distinct()
            .Select(messageType => rebusOptions.ResolveBroadcastTopic(messageType, shellId));

    private async Task UnsubscribeBestEffortAsync(IBus bus)
    {
        IReadOnlyList<string> topics;
        try
        {
            topics = GetBroadcastTopics(options.Value).ToList();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to list the Rebus broadcast topics to unsubscribe from");
            return;
        }

        foreach (var topic in topics)
        {
            try
            {
                await bus.Advanced.Topics.Unsubscribe(topic);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to unsubscribe the Rebus broadcast bus from topic {Topic}", topic);
            }
        }
    }

    private async Task LogFailureAsync(Task stop)
    {
        try
        {
            await stop;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to stop the Rebus broadcast bus after a cancelled stop");
        }
    }
}
