using Elsa.Common.Entities;

namespace Elsa.Common.Multitenancy;

internal static class MemoryRuntimeRecordOwnership
{
    public static string? GetWriteTenant(Entity record, ITenantAccessor? tenantAccessor)
    {
        if (tenantAccessor == null)
        {
            return record.TenantId;
        }

        var tenant = tenantAccessor.TenantId;
        if (record.TenantId != null && record.TenantId != tenant)
        {
            throw new InvalidOperationException("The record belongs to a different tenant.");
        }

        return tenant;
    }

    public static void DemandOwner(Entity? record, ITenantAccessor? tenantAccessor)
    {
        if (record != null && tenantAccessor != null && !TenantVisibility.CanReplace(record.TenantId, tenantAccessor.TenantId))
        {
            throw new InvalidOperationException("The record belongs to a different tenant.");
        }
    }

    public static IQueryable<T> Visible<T>(IQueryable<T> records, ITenantAccessor? tenantAccessor, bool tenantAgnostic = false)
        where T : Entity =>
        tenantAccessor == null ? records : records.WhereVisibleToTenant(tenantAccessor.TenantId, tenantAgnostic);

    public static IQueryable<T> Owned<T>(IQueryable<T> records, ITenantAccessor? tenantAccessor)
        where T : Entity
    {
        if (tenantAccessor == null)
        {
            return records;
        }

        var tenant = tenantAccessor.TenantId;
        return records.Where(record => record.TenantId == tenant || record.TenantId == null && tenant == Tenant.DefaultTenantId);
    }

    /// <summary>
    /// Stamps the write tenant and refuses a replace that would take a row from another tenant
    /// or from <c>*</c>. A repeated ID in one batch is an update of the row established by the
    /// earlier item, even when that row was absent before the batch started.
    /// </summary>
    public static void ClaimWrite(
        Entity record,
        Entity? existing,
        ITenantAccessor? tenantAccessor,
        IDictionary<string, string?> tenantIdsById,
        Func<string, InvalidOperationException> conflict)
    {
        // Unconditional so a named tenant cannot insert '*'. Matches EF ApplyTenantId
        // (core/src/modules/Elsa.Persistence.EFCore.Common/EntityHandlers/ApplyTenantId.cs:37).
        record.TenantId = GetWriteTenant(record, tenantAccessor);

        if (tenantAccessor == null)
        {
            return;
        }

        if (tenantIdsById.TryGetValue(record.Id, out var stagedTenantId))
        {
            if (!TenantVisibility.CanReplace(stagedTenantId, tenantAccessor.TenantId))
            {
                throw conflict(record.Id);
            }

            // A repeated ID in one batch is an update of the row established by the
            // earlier item, even when that row was absent before the batch started.
            record.TenantId = stagedTenantId;
            return;
        }

        if (existing != null)
        {
            if (!TenantVisibility.CanReplace(existing.TenantId, tenantAccessor.TenantId))
            {
                throw conflict(record.Id);
            }

            // An accepted update may change the payload, but it must not rehome the row.
            record.TenantId = existing.TenantId;
        }

        tenantIdsById.Add(record.Id, record.TenantId);
    }
}
