using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Exceptions;
using Elsa.Identity.Models;

namespace Elsa.Identity.Services;

/// <summary>
/// Shared duplicate-name pre-check for identity entities whose names are unique within a tenant and across the
/// shared (<c>*</c>) scope (users and applications).
/// </summary>
/// <remarks>
/// A named tenant sees its own rows and <c>*</c> rows; creating a <c>*</c> entity looks across every tenant.
/// Unique indexes do not protect <c>NULL</c>-tenant rows on PostgreSQL, SQLite and MySQL, nor can they express
/// the shared-scope rule, so the check runs here on every store.
/// </remarks>
internal static class IdentityNameUniqueness
{
    public static async Task EnsureUserNameAvailableAsync(
        IUserStore userStore,
        ITenantAccessor tenantAccessor,
        string trimmedName,
        CancellationToken cancellationToken)
    {
        var existing = await FindSameNamedAsync(
            trimmedName,
            tenantAccessor.TenantId,
            (tenantAgnostic, ct) => userStore.FindManyAsync(new UserFilter
            {
                Name = trimmedName,
                TenantAgnostic = tenantAgnostic
            }, ct),
            x => x.Name,
            cancellationToken);

        if (existing is not null)
            throw new DuplicateIdentityException($"A user named '{existing.Name}' already exists.");
    }

    public static async Task EnsureApplicationNameAvailableAsync(
        IApplicationStore applicationStore,
        ITenantAccessor tenantAccessor,
        string trimmedName,
        CancellationToken cancellationToken)
    {
        var existing = await FindSameNamedAsync(
            trimmedName,
            tenantAccessor.TenantId,
            (tenantAgnostic, ct) => applicationStore.FindManyAsync(new ApplicationFilter
            {
                Name = trimmedName,
                TenantAgnostic = tenantAgnostic
            }, ct),
            x => x.Name,
            cancellationToken);

        if (existing is not null)
            throw new DuplicateIdentityException($"An application named '{existing.Name}' already exists.");
    }

    private static async Task<T?> FindSameNamedAsync<T>(
        string trimmedName,
        string? currentTenantId,
        Func<bool, CancellationToken, Task<IEnumerable<T>>> findMany,
        Func<T, string?> nameSelector,
        CancellationToken cancellationToken)
        where T : class
    {
        var tenantAgnostic = currentTenantId == Tenant.AgnosticTenantId;
        var candidates = await findMany(tenantAgnostic, cancellationToken);
        return candidates.FirstOrDefault(x => string.Equals(nameSelector(x), trimmedName, StringComparison.Ordinal));
    }
}
