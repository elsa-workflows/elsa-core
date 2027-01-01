using Elsa.Common.Multitenancy;
using Elsa.Mediator.Contracts;
using Elsa.Workflows.Runtime.Entities;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime;

/// <inheritdoc />
public class DefaultActivityExecutionManager : IActivityExecutionManager
{
    private readonly IActivityExecutionStore store;
    private readonly INotificationSender notificationSender;
    private readonly ITenantAccessor? tenantAccessor;

    /// <summary>
    /// Initializes a manager that does not consult an ambient tenant. Ownership checks then pass for every record.
    /// </summary>
    [Obsolete("Use the constructor that accepts an ITenantAccessor. Removed in the next major version.")]
    public DefaultActivityExecutionManager(IActivityExecutionStore store, INotificationSender notificationSender)
        : this(store, notificationSender, null!)
    {
    }

    /// <summary>
    /// Initializes a manager that consults <paramref name="tenantAccessor"/> for delete ownership.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public DefaultActivityExecutionManager(IActivityExecutionStore store, INotificationSender notificationSender, ITenantAccessor tenantAccessor)
    {
        this.store = store;
        this.notificationSender = notificationSender;
        this.tenantAccessor = tenantAccessor;
    }

    /// <inheritdoc />
    public async Task<long> DeleteManyAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var records = (await store.FindManyAsync(filter, cancellationToken)).ToList();
        var owned = records.Where(record => TenantVisibility.CanWrite(record.TenantId, tenantAccessor, typeof(ActivityExecutionRecord))).ToList();
        if (owned.Count == 0)
        {
            return 0;
        }

        var deleted = await store.DeleteManyAsync(new ActivityExecutionRecordFilter
        {
            Ids = owned.Select(record => record.Id).ToList()
        }, cancellationToken);

        if (deleted == 0)
        {
            return 0;
        }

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
