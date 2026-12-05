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
    /// A publish resets latest and published flags on rows of one tenant.
    /// Under a shared-write grant that tenant is <see cref="Tenant.AgnosticTenantId"/>.
    /// Otherwise it is <paramref name="ambientTenantId"/>, and shared rows stay as they are.
    /// </summary>
    public static bool IsPublicationTenant(string? versionTenantId, string ambientTenantId, bool sharedWriteGranted)
    {
        if (sharedWriteGranted)
            return versionTenantId == Tenant.AgnosticTenantId;

        if (ambientTenantId == Tenant.AgnosticTenantId)
            return false;

        if (string.IsNullOrEmpty(ambientTenantId))
            return versionTenantId == Tenant.DefaultTenantId || versionTenantId is null;

        return versionTenantId == ambientTenantId;
    }

    /// <summary>
    /// Query form of <see cref="IsPublicationTenant"/>. EF Core can translate it; in-memory callers use the bool.
    /// </summary>
    public static IQueryable<TEntity> WherePublicationTenant<TEntity>(this IQueryable<TEntity> query, string ambientTenantId, bool sharedWriteGranted)
        where TEntity : Entity
    {
        if (sharedWriteGranted)
            return query.Where(entity => entity.TenantId == Tenant.AgnosticTenantId);

        if (ambientTenantId == Tenant.AgnosticTenantId)
            return query.Where(_ => false);

        if (string.IsNullOrEmpty(ambientTenantId))
            return query.Where(entity => entity.TenantId == Tenant.DefaultTenantId || entity.TenantId == null);

        return query.Where(entity => entity.TenantId == ambientTenantId);
    }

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
}
