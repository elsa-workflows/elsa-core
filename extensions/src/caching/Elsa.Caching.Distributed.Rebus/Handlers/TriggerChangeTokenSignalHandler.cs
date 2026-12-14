using Elsa.Caching.Distributed.Rebus.Messages;
using JetBrains.Annotations;
using Rebus.Handlers;

namespace Elsa.Caching.Distributed.Rebus.Handlers;

/// <summary>
/// Triggers the change token of a signal that was broadcast by this or another instance of the shell.
/// </summary>
/// <remarks>
/// A port of the MassTransit consumer. It triggers the token on the invoker, not on the signaler, so the signal is not published
/// again. If retries are exhausted and the signal is dropped, that instance may keep stale entries until the next signal.
/// </remarks>
[UsedImplicitly]
public class TriggerChangeTokenSignalHandler(IChangeTokenSignalInvoker changeTokenSignalInvoker) : IHandleMessages<TriggerChangeTokenSignalMessage>
{
    /// <inheritdoc />
    public async Task Handle(TriggerChangeTokenSignalMessage message)
    {
        await changeTokenSignalInvoker.TriggerTokenAsync(message.Key);
    }
}
