using Elsa.ServiceBus.Rebus.Messages;
using Elsa.Workflows;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Requests;
using JetBrains.Annotations;
using Rebus.Handlers;

namespace Elsa.ServiceBus.Rebus.Handlers;

/// <summary>
/// Delivers the stimuli that <c>RebusStimulusDispatcher</c> sends to the work queue.
/// </summary>
/// <remarks>
/// A port of the MassTransit stimulus consumer. A request that names neither an activity type nor a stimulus hash is rejected,
/// and any failure is rethrown, so Rebus retries the message and finally moves it to the work error queue.
/// </remarks>
[UsedImplicitly]
public class DispatchStimulusRequestHandler(IStimulusSender stimulusSender, IPayloadSerializer payloadSerializer) : IHandleMessages<DispatchStimulusMessage>
{
    /// <inheritdoc />
    public async Task Handle(DispatchStimulusMessage message)
    {
        var request = payloadSerializer.Deserialize<DispatchStimulusRequest>(message.SerializedRequest);

        if (request.ActivityTypeName != null)
        {
            await stimulusSender.SendAsync(request.ActivityTypeName, request.Stimulus!, request.Metadata);
            return;
        }

        if (request.StimulusHash != null)
        {
            await stimulusSender.SendAsync(request.StimulusHash, request.Metadata);
            return;
        }

        throw new InvalidOperationException("Either ActivityTypeName or StimulusHash must be specified.");
    }
}
