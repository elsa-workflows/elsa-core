using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;

namespace Elsa.Workflows.Runtime;

/// <inheritdoc />
public class DefaultActivityExecutionManager(IActivityExecutionStore store, INotificationSender notificationSender, ITenantAccessor tenantAccessor) : IActivityExecutionManager
{
    /// <inheritdoc />
    public async Task<long> DeleteManyAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var records = (await store.FindManyAsync(filter, cancellationToken)).ToList();
        var owned = records.Where(record => TenantVisibility.CanReplace(record.TenantId, tenantAccessor.TenantId)).ToList();
        if (owned.Count == 0)
        {
            return 0;
        }

        var deleted = await store.DeleteManyAsync(new ActivityExecutionRecordFilter
        {
            Ids = owned.Select(record => record.Id).ToList()
        }, cancellationToken);

        foreach (var record in owned)
        {
            await notificationSender.SendAsync(new ActivityExecutionRecordDeleted(record), cancellationToken);
        }

        return deleted;
    }

    /// <inheritdoc />
    public async Task SaveAsync(ActivityExecutionRecord record, CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(record, cancellationToken);
        await notificationSender.SendAsync(new ActivityExecutionRecordUpdated(record), cancellationToken);
    }
}
