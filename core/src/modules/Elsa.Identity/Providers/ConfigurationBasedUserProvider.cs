using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Services;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Identity.Providers;

/// <summary>
/// Represents a user provider that finds users using <see cref="UsersOptions"/>.
/// </summary>
[PublicAPI]
public class ConfigurationBasedUserProvider : IUserProvider
{
    private readonly IOptions<UsersOptions> _options;
    private readonly ITenantAccessor? _tenantAccessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationBasedUserProvider"/> class.
    /// </summary>
    public ConfigurationBasedUserProvider(IOptions<UsersOptions> options) : this(options, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConfigurationBasedUserProvider"/> class with ambient tenant filtering.
    /// </summary>
    [ActivatorUtilitiesConstructor]
    public ConfigurationBasedUserProvider(IOptions<UsersOptions> options, ITenantAccessor? tenantAccessor = null)
    {
        _options = options;
        _tenantAccessor = tenantAccessor;
    }

    /// <inheritdoc />
    public Task<IEnumerable<User>> FindManyAsync(UserFilter filter, CancellationToken cancellationToken = default)
    {
        var users = Filter(_options.Value.Users.AsQueryable(), filter).ToList();
        return Task.FromResult<IEnumerable<User>>(users);
    }

    /// <inheritdoc />
    public Task<User?> FindAsync(UserFilter filter, CancellationToken cancellationToken = default)
    {
        var users = Filter(_options.Value.Users.AsQueryable(), filter);
        var user = UserLookupRanking.SelectPreferred(users, filter.Name);
        return Task.FromResult(user);
    }

    private IQueryable<User> Filter(IQueryable<User> queryable, UserFilter filter) =>
        filter.Apply(queryable.WhereVisibleToTenant(_tenantAccessor, filter.TenantAgnostic));
}