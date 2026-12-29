using Elsa.Common;
using Elsa.Extensions;
using Elsa.ServiceBus.AzureServiceBus.Activities;
using Elsa.ServiceBus.AzureServiceBus.Contracts;
using Elsa.ServiceBus.AzureServiceBus.Models;
using Elsa.ServiceBus.AzureServiceBus.Services;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using JetBrains.Annotations;

namespace Elsa.ServiceBus.AzureServiceBus.Tasks;

/// <summary>
/// Creates workers for each trigger &amp; bookmark in response to updated workflow trigger indexes and bookmarks.
/// </summary>
[UsedImplicitly]
public class StartWorkers(ITriggerStore triggerStore, IBookmarkStore bookmarkStore, IWorkerManager workerManager) : BackgroundTask
{
    /// <inheritdoc />
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        var activityType = ActivityTypeNameHelper.GenerateTypeName<MessageReceived>();
        var triggerFilter = new TriggerFilter
        {
            Name = activityType
        };
        var triggers = (await triggerStore.FindManyAsync(triggerFilter, cancellationToken)).ToList();
        var bookmarkFilter = new BookmarkFilter
        {
            Name = activityType
        };
        var bookmarks = (await bookmarkStore.FindManyAsync(bookmarkFilter, cancellationToken)).ToList();

        foreach (var trigger in triggers)
        {
            var stimulus = trigger.GetPayload<MessageReceivedStimulus>();
            await StartTriggerWorkerAsync(trigger.TenantId, stimulus, cancellationToken);
        }

        foreach (var bookmark in bookmarks)
        {
            var stimulus = bookmark.GetPayload<MessageReceivedStimulus>();
            await workerManager.StartWorkerAsync(stimulus.QueueOrTopic, stimulus.Subscription, cancellationToken);
        }
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private Task StartTriggerWorkerAsync(string? storedTenantId, MessageReceivedStimulus stimulus, CancellationToken cancellationToken) =>
        workerManager is WorkerManager concrete
            ? concrete.StartWorkerForTriggerAsync(stimulus.QueueOrTopic, stimulus.Subscription, storedTenantId, cancellationToken)
            : workerManager.StartWorkerAsync(stimulus.QueueOrTopic, stimulus.Subscription, cancellationToken);
}