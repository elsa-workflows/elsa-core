using Microsoft.Extensions.Logging;
using Rebus.Messages;
using Rebus.Retry;
using Rebus.Transport;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Logs a broadcast that has failed its last delivery attempt and drops it. A broadcast has no error queue: its source queue
/// belongs to one instance and is removed with it, so a message moved to the shell's shared error queue could not be replayed
/// to the instance that failed it, and replaying it to the shell's work queue would reach the wrong consumers.
/// </summary>
public class LogAndDropErrorHandler(ILogger logger, int maxDeliveryAttempts) : IErrorHandler
{
    /// <inheritdoc />
    public Task HandlePoisonMessage(TransportMessage transportMessage, ITransactionContext transactionContext, ExceptionInfo exception)
    {
        logger.LogError(
            "Dropping broadcast message {MessageId} of type {MessageType} after {MaxDeliveryAttempts} failed delivery attempts. Broadcasts are not replayed. {ExceptionDetails}",
            transportMessage.Headers.GetValueOrDefault(Headers.MessageId),
            transportMessage.Headers.GetValueOrDefault(Headers.Type),
            maxDeliveryAttempts,
            exception.Details);

        return Task.CompletedTask;
    }
}
