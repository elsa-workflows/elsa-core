using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Nats.Activities;
using Elsa.Nats.Models;
using Elsa.Nats.Notifications;
using Elsa.Nats.Utilities;
using Elsa.Workflows.Helpers;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Options;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Nats.Handlers;

/// <summary>
/// Handles <see cref="NatsMessageReceivedNotification"/> and invokes matching workflow triggers and bookmarks.
/// </summary>
[UsedImplicitly]
internal class TriggerNatsWorkflows(ITriggerInvoker triggerInvoker, IBookmarkQueue bookmarkQueue, IServiceProvider serviceProvider, ILogger<TriggerNatsWorkflows>? logger = null) :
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
            // A failing trigger must not prevent the remaining triggers of this message from being invoked.
            try
            {
                await triggerInvoker.InvokeAsync(new InvokeTriggerRequest
                {
                    Workflow = binding.Workflow,
                    ActivityId = binding.TriggerActivityId,
                    Input = input,
                }, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogError(ex, "Failed to invoke workflow trigger {TriggerId} for activity {ActivityId}", binding.TriggerId, binding.TriggerActivityId);
            }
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

            // A failing binding must not prevent the remaining bindings of this message from being enqueued.
            try
            {
                await EnqueueBookmarkAsync(binding, queueItem, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogError(ex, "Failed to enqueue bookmark {BookmarkId} for workflow instance {WorkflowInstanceId}", binding.BookmarkId, binding.WorkflowInstanceId);
            }
        }
    }

    private async Task EnqueueBookmarkAsync(NatsBookmarkBinding binding, NewBookmarkQueueItem queueItem, CancellationToken cancellationToken)
    {
        // The bookmark belongs to the tenant it was created for, which is not necessarily the tenant under which
        // the subscription dispatches. Enqueue in that tenant's scope so the queue store accepts the item and,
        // for tenants with their own database, the tenant's store is used.
        var tenant = await ResolveTenantAsync(binding.TenantId, cancellationToken);

        if (tenant == null)
        {
            // When the tenant could not be resolved, the ambient queue may belong to a different tenant and its
            // store would reject or misfile the item. The tenant's scope can be opened from the tenant ID alone.
            if (!string.IsNullOrEmpty(binding.TenantId) && serviceProvider.GetService<ITenantScopeFactory>() != null)
            {
                tenant = new Tenant
                {
                    Id = binding.TenantId,
                    Name = binding.TenantId,
                };
            }
            else
            {
                await bookmarkQueue.EnqueueAsync(queueItem, cancellationToken);
                return;
            }
        }

        await using var tenantScope = serviceProvider.GetRequiredService<ITenantScopeFactory>().CreateScope(tenant);
        await tenantScope.ServiceProvider.GetRequiredService<IBookmarkQueue>().EnqueueAsync(queueItem, cancellationToken);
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
