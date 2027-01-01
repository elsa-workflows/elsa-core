using Elsa.Identity.Entities;
using Elsa.Identity.Models;

namespace Elsa.Identity.Contracts;

/// <summary>
/// Represents an application store.
/// </summary>
public interface IApplicationStore
{
    /// <summary>
    /// Saves the application.
    /// </summary>
    /// <param name="application">The application to save.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The task.</returns>
    Task SaveAsync(Application application, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Removes the applications matching the specified filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The task.</returns>
    Task DeleteAsync(ApplicationFilter filter, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Finds all applications matching the specified filter.
    /// </summary>
    /// <remarks>
    /// The default implementation calls <see cref="FindAsync"/> and returns zero or one item, which is
    /// what stores that predate this member can do. Override this for accurate duplicate detection.
    /// </remarks>
    /// <param name="filter">The filter.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The applications matching the specified filter.</returns>
    async Task<IEnumerable<Application>> FindManyAsync(ApplicationFilter filter, CancellationToken cancellationToken = default)
    {
        var application = await FindAsync(filter, cancellationToken);
        if (application is null)
        {
            return [];
        }

        return [application];
    }

    /// <summary>
    /// Finds the application matching the specified filter.
    /// </summary>
    /// <param name="filter">The filter.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The application matching the specified filter.</returns>
    Task<Application?> FindAsync(ApplicationFilter filter, CancellationToken cancellationToken = default);
}