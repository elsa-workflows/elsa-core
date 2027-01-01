using Elsa.Identity.Entities;
using Elsa.Identity.Models;

namespace Elsa.Identity.Contracts;

/// <summary>
/// Represents a provider of users.
/// </summary>
public interface IUserProvider
{
    /// <summary>
    /// Finds all users matching the specified filter.
    /// </summary>
    /// <remarks>
    /// The default implementation calls <see cref="FindAsync"/> and returns zero or one item, which is
    /// what providers that predate this member can do. Override this when more than one visible user can
    /// match, for example a tenant-owned user and a tenant-agnostic user that share a name.
    /// </remarks>
    /// <param name="filter">The filter to use.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The users matching the specified filter.</returns>
    async Task<IEnumerable<User>> FindManyAsync(UserFilter filter, CancellationToken cancellationToken = default)
    {
        var user = await FindAsync(filter, cancellationToken);
        if (user is null)
        {
            return [];
        }

        return [user];
    }

    /// <summary>
    /// Finds a user matching the specified filter.
    /// </summary>
    /// <param name="filter">The filter to use.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The user if found, otherwise <c>null</c>.</returns>
    Task<User?> FindAsync(UserFilter filter, CancellationToken cancellationToken = default);
}