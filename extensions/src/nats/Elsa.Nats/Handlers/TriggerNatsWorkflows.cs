using Elsa.Mediator.Contracts;
using Elsa.Nats.Activities;
using Elsa.Nats.Notifications;
using Elsa.Nats.Utilities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Options;
using JetBrains.Annotations;

namespace Elsa.Nats.Handlers;

/// <summary>
/// Handles <see cref="NatsMessageReceivedNotification"/> and invokes matching workflow triggers and bookmarks.
/// </summary>
[UsedImplicitly]
internal class TriggerNatsWorkflows(ITriggerInvoker triggerInvoker, IBookmarkQueue bookmarkQueue) :
    INotificationHandler<NatsMessageReceivedNotification>
{
    private static readonly string ActivityTypeName = ActivityTypeNameHelper.GenerateTypeName<NatsMessageReceived>();

    public async Task HandleAsync(NatsMessageReceivedNotification notification, CancellationToken cancellationToken)
    {
        var subscriber = notification.Subscriber;
        var transportMessage = notification.TransportMessage;
        var subject = transportMessage.Subject;

        var input = new Dictionary<string, object>
        {
            [NatsMessageReceived.InputKey] = transportMessage
        };

        var matchingTriggers = subscriber.TriggerBindings.Values
            .Where(b => string.Equals(b.Stimulus.QueueGroup ?? string.Empty, notification.QueueGroup ?? string.Empty, StringComparison.Ordinal)
                && b.Stimulus.Subjects.Any(pattern => NatsSubjects.IsMatch(pattern, subject)))
            .ToList();

        var matchingBookmarks = subscriber.BookmarkBindings.Values
            .Where(b => string.Equals(b.Stimulus.QueueGroup ?? string.Empty, notification.QueueGroup ?? string.Empty, StringComparison.Ordinal)
                && b.Stimulus.Subjects.Any(pattern => NatsSubjects.IsMatch(pattern, subject)))
            .ToList();

        foreach (var binding in matchingTriggers)
        {
            await triggerInvoker.InvokeAsync(new InvokeTriggerRequest
            {
                Workflow = binding.Workflow,
                ActivityId = binding.TriggerActivityId,
                Input = input,
            }, cancellationToken);
        }

        foreach (var binding in matchingBookmarks)
        {
            await bookmarkQueue.EnqueueAsync(new NewBookmarkQueueItem
            {
                WorkflowInstanceId = binding.WorkflowInstanceId,
                BookmarkId = binding.BookmarkId,
                CorrelationId = binding.CorrelationId,
                TenantId = binding.TenantId,
                Options = new ResumeBookmarkOptions
                {
                    Input = input,
                },
                ActivityTypeName = ActivityTypeName,
            }, cancellationToken);
        }
    }
}
