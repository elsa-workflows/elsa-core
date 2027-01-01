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
    private readonly bool tenancyEnabled;

    // SQL providers bind each ID as a parameter; stay under the ~2,100 parameter limit.
    private const int BatchSize = 500;

    /// <summary>
    /// Initializes a manager that does not consult an ambient tenant. Ownership checks then pass for every record.
    /// </summary>
    [Obsolete("Use the constructor that accepts an ITenantAccessor. Removed in the next major version.")]
    public DefaultActivityExecutionManager(IActivityExecutionStore store, INotificationSender notificationSender)
        : this(store, notificationSender, null!)
    {
    }

    /// <summary>
    /// Initializes a manager that consults <paramref name="tenantAccessor"/> for delete ownership
    /// and <paramref name="tenancyStatus"/> for whether ownership is enforced.
    /// When <paramref name="tenancyStatus"/> is null, ownership is enforced. Only a registered status that reports false relaxes ownership.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public DefaultActivityExecutionManager(
        IActivityExecutionStore store,
        INotificationSender notificationSender,
        ITenantAccessor tenantAccessor,
        ITenancyStatus? tenancyStatus = null)
    {
        this.store = store;
        this.notificationSender = notificationSender;
        this.tenantAccessor = tenantAccessor;
        tenancyEnabled = tenancyStatus?.IsEnabled ?? true;
    }

    /// <inheritdoc />
    public async Task<long> DeleteManyAsync(ActivityExecutionRecordFilter filter, CancellationToken cancellationToken = default)
    {
        var records = (await store.FindManyAsync(filter, cancellationToken)).ToList();
        var owned = records.Where(record => TenantVisibility.CanWrite(record.TenantId, tenantAccessor, typeof(ActivityExecutionRecord), tenancyEnabled)).ToList();
        if (owned.Count == 0)
        {
            return 0;
        }

        var total = 0L;
        foreach (var batch in owned.Chunk(BatchSize))
        {
            var count = await store.DeleteManyAsync(new ActivityExecutionRecordFilter
            {
                Ids = batch.Select(record => record.Id).ToList()
            }, cancellationToken);

            if (count > 0)
            {
                foreach (var record in batch)
                {
                    await notificationSender.SendAsync(new ActivityExecutionRecordDeleted(record), cancellationToken);
                }
            }

            total += count;
        }

        return total;
    }

    /// <inheritdoc />
    public async Task SaveAsync(ActivityExecutionRecord record, CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(record, cancellationToken);
        await notificationSender.SendAsync(new ActivityExecutionRecordUpdated(record), cancellationToken);
    }
}
