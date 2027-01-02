using Elsa.Common.Entities;
using Elsa.Common.Services;
using Elsa.Identity.Exceptions;

namespace Elsa.Identity.Services;

/// <summary>
/// Memory counterpart of the EF <c>PerTenantIdentityUniqueness</c> indexes on
/// <c>(TenantId, Name)</c> and <c>(TenantId, ClientId)</c>.
/// </summary>
internal static class MemoryIdentityUniqueness
{
    /// <summary>
    /// Throws when another Id in the same tenant already owns <paramref name="keySelector"/>.
    /// Same-Id upserts are allowed so a row can rename itself.
    /// </summary>
    public static void EnsureAvailable<T>(
        MemoryStore<T> store,
        T entity,
        Func<T, string?> keySelector,
        string keyName)
        where T : Entity
    {
        var key = keySelector(entity);
        var existing = store.Find(candidate =>
            SameTenant(candidate.TenantId, entity.TenantId)
            && candidate.Id != entity.Id
            && keySelector(candidate) == key);

        if (existing is not null)
        {
            throw new DuplicateIdentityException(
                $"A {typeof(T).Name.ToLowerInvariant()} already exists with {keyName} '{key}' in tenant '{entity.TenantId}'.");
        }
    }

    /// <summary>
    /// A <c>NULL</c> and a <c>''</c> tenant ID both count as the default tenant, matching Dapper's COALESCE reads
    /// and the unique-index pre-checks. Unique indexes themselves do not treat those values as equal on PostgreSQL,
    /// SQLite or MySQL.
    /// </summary>
    private static bool SameTenant(string? left, string? right) =>
        string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.Ordinal);
}
