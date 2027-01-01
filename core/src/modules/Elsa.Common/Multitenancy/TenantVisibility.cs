using Elsa.Common.Entities;

namespace Elsa.Common.Multitenancy;

/// <summary>
/// Memory-store counterpart of EF Core <c>SetTenantIdFilter</c>.
/// A row is visible when its <see cref="Entity.TenantId"/> matches the ambient tenant,
/// is <see cref="Tenant.AgnosticTenantId"/>, or is null while the ambient tenant is the default.
/// </summary>
public static class TenantVisibility
{
    /// <summary>
    /// Returns whether <paramref name="entityTenantId"/> is visible under <paramref name="ambientTenantId"/>.
    /// </summary>
    public static bool IsVisible(string? entityTenantId, string ambientTenantId) =>
        entityTenantId == ambientTenantId
        || entityTenantId == Tenant.AgnosticTenantId
        || entityTenantId is null && ambientTenantId == Tenant.DefaultTenantId;

    /// <summary>
    /// Write counterpart of <see cref="IsVisible"/>. <c>*</c> is visible to every tenant, but only an
    /// agnostic writer may replace it. Named tenants may replace their own rows (and the default tenant
    /// may replace a null <see cref="Entity.TenantId"/>).
    /// </summary>
    public static bool CanReplace(string? existingTenantId, string writerTenantId) =>
        existingTenantId == writerTenantId
        || existingTenantId is null && writerTenantId == Tenant.DefaultTenantId;

    /// <summary>
    /// CAS match for an upsert. Named rows are owned by the <paramref name="ambientTenantId"/>
    /// (Memory <see cref="CanReplace"/>), not by a forged source <c>TenantId</c>. A <c>*</c> row
    /// is replaceable only when both the incoming entity and the ambient writer are <c>*</c>.
    /// </summary>
    public static bool CanReplaceOwnedRow(string? existingTenantId, string? sourceTenantId, string ambientTenantId)
    {
        if (existingTenantId == Tenant.AgnosticTenantId)
            return sourceTenantId == Tenant.AgnosticTenantId && ambientTenantId == Tenant.AgnosticTenantId;

        return CanReplace(existingTenantId, ambientTenantId);
    }

    /// <summary>
    /// Restricts <paramref name="queryable"/> to rows visible to <paramref name="ambientTenantId"/>,
    /// unless <paramref name="tenantAgnostic"/> is set (EF <c>IgnoreQueryFilters</c>).
    /// </summary>
    public static IQueryable<T> WhereVisibleToTenant<T>(this IQueryable<T> queryable, string ambientTenantId, bool tenantAgnostic = false)
        where T : Entity
    {
        if (tenantAgnostic)
            return queryable;

        return queryable.Where(entity =>
            entity.TenantId == ambientTenantId
            || entity.TenantId == Tenant.AgnosticTenantId
            || entity.TenantId == null && ambientTenantId == Tenant.DefaultTenantId);
    }

    /// <summary>
    /// Restricts <paramref name="queryable"/> to rows visible to <paramref name="tenantAccessor"/>.
    /// When <paramref name="tenantAccessor"/> is null, tenancy is off and every row is returned.
    /// </summary>
    public static IQueryable<T> WhereVisibleToTenant<T>(this IQueryable<T> queryable, ITenantAccessor? tenantAccessor, bool tenantAgnostic = false)
        where T : Entity =>
        tenantAccessor == null ? queryable : queryable.WhereVisibleToTenant(tenantAccessor.TenantId, tenantAgnostic);

    /// <summary>
    /// Whether delete and replace ownership is enforced.
    /// Off when multitenancy is disabled or the accessor is missing, matching EF
    /// <c>WhereTenantCanWrite</c> (a no-op while <c>TenantsOptions.IsEnabled</c> is false).
    /// </summary>
    public static bool IsOwnershipEnforced(bool tenancyEnabled, ITenantAccessor? tenantAccessor) =>
        tenancyEnabled && tenantAccessor != null;

    /// <summary>
    /// Restricts <paramref name="queryable"/> to rows the writer may delete or replace.
    /// Unlike <see cref="WhereVisibleToTenant{T}(IQueryable{T}, string, bool)"/>, this excludes <c>*</c>
    /// for a named tenant unless a <see cref="SharedTenantWriteScope"/> is active for <typeparamref name="T"/>.
    /// When <paramref name="tenantAccessor"/> is null, tenancy is off and every row is returned.
    /// </summary>
    public static IQueryable<T> WhereOwnedByTenant<T>(this IQueryable<T> queryable, ITenantAccessor? tenantAccessor)
        where T : Entity =>
        queryable.WhereOwnedByTenant(tenantAccessor, tenancyEnabled: true);

    /// <summary>
    /// Restricts <paramref name="queryable"/> to rows the writer may delete or replace.
    /// When <paramref name="tenancyEnabled"/> is false, every row is returned.
    /// </summary>
    public static IQueryable<T> WhereOwnedByTenant<T>(this IQueryable<T> queryable, ITenantAccessor? tenantAccessor, bool tenancyEnabled)
        where T : Entity
    {
        if (!IsOwnershipEnforced(tenancyEnabled, tenantAccessor))
        {
            return queryable;
        }

        var tenant = tenantAccessor!.TenantId;
        var canWriteShared = SharedTenantWriteScope.IsGranted(typeof(T));
        return queryable.Where(record =>
            record.TenantId == tenant
            || record.TenantId == null && tenant == Tenant.DefaultTenantId
            || canWriteShared && record.TenantId == Tenant.AgnosticTenantId);
    }

    /// <summary>
    /// Whether the writer may delete or replace a row with <paramref name="entityTenantId"/>.
    /// A null accessor is tenancy-off (always true). A <c>*</c> row is owned by an agnostic writer
    /// or while a <see cref="SharedTenantWriteScope"/> is active for <paramref name="entityType"/>.
    /// </summary>
    public static bool CanWrite(string? entityTenantId, ITenantAccessor? tenantAccessor, Type entityType) =>
        CanWrite(entityTenantId, tenantAccessor, entityType, tenancyEnabled: true);

    /// <summary>
    /// Whether the writer may delete or replace a row with <paramref name="entityTenantId"/>.
    /// When <paramref name="tenancyEnabled"/> is false, every row is writable.
    /// </summary>
    public static bool CanWrite(string? entityTenantId, ITenantAccessor? tenantAccessor, Type entityType, bool tenancyEnabled)
    {
        if (!IsOwnershipEnforced(tenancyEnabled, tenantAccessor))
        {
            return true;
        }

        if (CanReplace(entityTenantId, tenantAccessor!.TenantId))
        {
            return true;
        }

        return entityTenantId == Tenant.AgnosticTenantId && SharedTenantWriteScope.IsGranted(entityType);
    }

    /// <summary>
    /// Tenant to stamp on a write. When <paramref name="tenantAccessor"/> is null, tenancy is off
    /// and the record's <see cref="Entity.TenantId"/> is kept. Otherwise a missing tenant is stamped
    /// with the ambient tenant, and a mismatch throws. A named tenant may write <c>*</c> only while
    /// a <see cref="SharedTenantWriteScope"/> is active for the entity type (EF
    /// <c>ApplyTenantId</c> at
    /// core/src/modules/Elsa.Persistence.EFCore.Common/EntityHandlers/ApplyTenantId.cs:37).
    /// </summary>
    public static string? GetWriteTenant(Entity record, ITenantAccessor? tenantAccessor)
    {
        if (tenantAccessor == null)
        {
            return record.TenantId;
        }

        var tenant = tenantAccessor.TenantId;
        if (record.TenantId == Tenant.AgnosticTenantId)
        {
            // Agnostic ambient already owns '*'. A named tenant needs SharedTenantWriteScope
            // for this CLR type (EF ApplyTenantId canWriteShared).
            if (!CanWrite(record.TenantId, tenantAccessor, record.GetType()))
            {
                throw new InvalidOperationException("The record belongs to a different tenant.");
            }

            return Tenant.AgnosticTenantId;
        }

        if (record.TenantId != null && record.TenantId != tenant)
        {
            throw new InvalidOperationException("The record belongs to a different tenant.");
        }

        return tenant;
    }

    /// <summary>
    /// Stamps the write tenant and refuses a replace that would take a row from another tenant
    /// or from <c>*</c>. A repeated ID in one batch is an update of the row established by the
    /// earlier item, even when that row was absent before the batch started.
    /// When the accessor is null, tenancy is off and existing-row ownership is not checked
    /// (runtime stores). Alteration stores use <see cref="ClaimWriteKeepingStoredTenant"/>.
    /// </summary>
    public static void ClaimWrite(
        Entity record,
        Entity? existing,
        ITenantAccessor? tenantAccessor,
        IDictionary<string, string?> tenantIdsById,
        Func<string, InvalidOperationException> conflict) =>
        ClaimWriteCore(record, existing, tenantAccessor, tenantIdsById, conflict, keepStoredTenantWhenTenancyOff: false);

    /// <summary>
    /// Memory alteration stores used this check even with no accessor: refuse a disallowed replace
    /// and keep the stored <see cref="Entity.TenantId"/>. Runtime <see cref="ClaimWrite"/> leaves
    /// that path off so tenancy-off stays as on main.
    /// </summary>
    public static void ClaimWriteKeepingStoredTenant(
        Entity record,
        Entity? existing,
        ITenantAccessor? tenantAccessor,
        IDictionary<string, string?> tenantIdsById,
        Func<string, InvalidOperationException> conflict) =>
        ClaimWriteCore(record, existing, tenantAccessor, tenantIdsById, conflict, keepStoredTenantWhenTenancyOff: true);

    private static void ClaimWriteCore(
        Entity record,
        Entity? existing,
        ITenantAccessor? tenantAccessor,
        IDictionary<string, string?> tenantIdsById,
        Func<string, InvalidOperationException> conflict,
        bool keepStoredTenantWhenTenancyOff)
    {
        // Stamps the write tenant. A named tenant may insert '*' only while SharedTenantWriteScope
        // is granted, matching EF ApplyTenantId
        // (core/src/modules/Elsa.Persistence.EFCore.Common/EntityHandlers/ApplyTenantId.cs:37).
        record.TenantId = GetWriteTenant(record, tenantAccessor);

        if (tenantAccessor == null)
        {
            if (keepStoredTenantWhenTenancyOff)
            {
                ProtectExisting(record, existing, tenantIdsById, conflict, Tenant.DefaultTenantId);
            }

            return;
        }

        if (tenantIdsById.TryGetValue(record.Id, out var stagedTenantId))
        {
            if (!CanWrite(stagedTenantId, tenantAccessor, record.GetType()))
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
            if (!CanWrite(existing.TenantId, tenantAccessor, record.GetType()))
            {
                throw conflict(record.Id);
            }

            // An accepted update may change the payload, but it must not rehome the row.
            record.TenantId = existing.TenantId;
        }

        tenantIdsById.Add(record.Id, record.TenantId);
    }

    /// <summary>
    /// Memory alteration stores used this check even with no accessor: refuse a disallowed replace
    /// and keep the stored <see cref="Entity.TenantId"/>.
    /// </summary>
    private static void ProtectExisting(
        Entity record,
        Entity? existing,
        IDictionary<string, string?> tenantIdsById,
        Func<string, InvalidOperationException> conflict,
        string ambientTenantId)
    {
        if (tenantIdsById.TryGetValue(record.Id, out var stagedTenantId))
        {
            if (!CanReplaceOwnedRow(stagedTenantId, record.TenantId, ambientTenantId))
            {
                throw conflict(record.Id);
            }

            record.TenantId = stagedTenantId;
            return;
        }

        if (existing == null)
        {
            tenantIdsById.Add(record.Id, record.TenantId);
            return;
        }

        if (!CanReplaceOwnedRow(existing.TenantId, record.TenantId, ambientTenantId))
        {
            throw conflict(record.Id);
        }

        record.TenantId = existing.TenantId;
        tenantIdsById.Add(record.Id, existing.TenantId);
    }
}
