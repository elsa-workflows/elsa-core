using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Nats.Activities;
using Elsa.Nats.Notifications;
using Elsa.Nats.Utilities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Nats.Handlers;

/// <summary>
/// Handles <see cref="NatsMessageReceivedNotification"/> and invokes matching workflow triggers and bookmarks.
/// </summary>
[UsedImplicitly]
internal class TriggerNatsWorkflows(ITriggerInvoker triggerInvoker, IBookmarkQueue bookmarkQueue, IServiceProvider serviceProvider) :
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
            var queueItem = new NewBookmarkQueueItem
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
            };

            // The bookmark belongs to the tenant it was created for, which is not necessarily the tenant under which
            // the subscription dispatches. Enqueue in that tenant's scope so the queue store accepts the item and,
            // for tenants with their own database, the tenant's store is used.
            var tenant = await ResolveTenantAsync(binding.TenantId, cancellationToken);

            if (tenant == null)
            {
                await bookmarkQueue.EnqueueAsync(queueItem, cancellationToken);
                continue;
            }

            await using var tenantScope = serviceProvider.GetRequiredService<ITenantScopeFactory>().CreateScope(tenant);
            await tenantScope.ServiceProvider.GetRequiredService<IBookmarkQueue>().EnqueueAsync(queueItem, cancellationToken);
        }
    }

    private async Task<Tenant?> ResolveTenantAsync(string? tenantId, CancellationToken cancellationToken)
    {
        var tenantService = serviceProvider.GetService<ITenantService>();

        if (tenantService == null || serviceProvider.GetService<ITenantScopeFactory>() == null)
        {
            return null;
        }

        var normalizedTenantId = tenantId ?? string.Empty;
        var tenant = await tenantService.FindAsync(normalizedTenantId, cancellationToken);

        // The tenant service knows only the tenants activated so far; the provider also knows one that activates later.
        if (tenant == null && serviceProvider.GetService<ITenantsProvider>() is { } tenantsProvider)
        {
            tenant = await tenantsProvider.FindAsync(TenantFilter.ById(normalizedTenantId), cancellationToken);
        }

        return tenant;
    }
}
