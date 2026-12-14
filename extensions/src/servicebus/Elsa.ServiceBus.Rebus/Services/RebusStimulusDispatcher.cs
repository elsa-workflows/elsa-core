using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using Elsa.Workflows.Runtime.Responses;
using Rebus.Bus;

namespace Elsa.ServiceBus.Rebus.Services;

/// <summary>
/// Implements <see cref="IStimulusDispatcher"/> on the shell's Rebus work bus, so exactly one instance of the shell delivers
/// each stimulus.
/// </summary>
/// <remarks>
/// A port of the MassTransit stimulus dispatcher, except that the message goes to the competing work queue instead of being
/// published to every consumer. Pausing the work bus at drain start pauses stimulus delivery too.
/// </remarks>
public class RebusStimulusDispatcher(IBus workBus, IPayloadSerializer payloadSerializer) : IStimulusDispatcher
{
    /// <inheritdoc />
    public async Task<DispatchStimulusResponse> SendAsync(DispatchStimulusRequest request, CancellationToken cancellationToken = default)
    {
        // The payload serializer keeps the type of the stimulus, which the bus serializer does not.
        await workBus.SendLocal(new DispatchStimulusMessage(payloadSerializer.Serialize(request))).WaitAsync(cancellationToken);
        return DispatchStimulusResponse.Empty;
    }
}
