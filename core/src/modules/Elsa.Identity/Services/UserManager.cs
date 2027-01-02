using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Workflows;

namespace Elsa.Identity.Services;

/// <summary>
/// Default implementation of <see cref="IUserManager"/>.
/// </summary>
/// <remarks>
/// User names are unique within a tenant and across the shared (<c>*</c>) scope. Two tenants can each hold a user
/// with the same name, but a tenant cannot reuse a name that a <c>*</c> user already holds, and a <c>*</c> user
/// cannot reuse a name that any tenant already holds. No index can express that shared-scope rule, so it is
/// checked here on every store. A <c>NULL</c> and a <c>''</c> tenant ID both count as the default tenant, because
/// unique indexes do not protect those rows on PostgreSQL, SQLite and MySQL.
/// </remarks>
public class UserManager(
    IIdentityGenerator identityGenerator,
    ISecretGenerator secretGenerator,
    ISecretHasher secretHasher,
    IUserStore userStore,
    ITenantAccessor tenantAccessor)
    : IUserManager
{
    /// <inheritdoc />
    public async Task<CreateUserResult> CreateUserAsync(
        string name,
        string? password = null,
        ICollection<string>? roles = null,
        CancellationToken cancellationToken = default)
    {
        // Trimmed so the duplicate check below and the store's per-tenant name index agree: SQL Server, for one,
        // ignores trailing spaces when comparing, which would otherwise turn a near-duplicate into a 500.
        name = name.Trim();

        await IdentityNameUniqueness.EnsureUserNameAvailableAsync(userStore, tenantAccessor, name, cancellationToken);

        var id = identityGenerator.GenerateId();
        var isPasswordGenerated = string.IsNullOrWhiteSpace(password);
        var plainTextPassword = isPasswordGenerated ? secretGenerator.Generate() : password!.Trim();
        var hashedPassword = secretHasher.HashSecret(plainTextPassword);

        var user = new User
        {
            Id = id,
            Name = name,
            // Set explicitly rather than relying on the Entity Framework saving handler, which does not run
            // on the in-memory path and left users unassigned there.
            TenantId = tenantAccessor.TenantId,
            Roles = roles ?? new List<string>(),
            HashedPassword = hashedPassword.EncodeSecret(),
            HashedPasswordSalt = hashedPassword.EncodeSalt()
        };

        await userStore.SaveAsync(user, cancellationToken);

        return new CreateUserResult(user, plainTextPassword, isPasswordGenerated);
    }
}
