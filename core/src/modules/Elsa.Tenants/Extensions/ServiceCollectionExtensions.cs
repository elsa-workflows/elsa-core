using Elsa.Common.Multitenancy;
using Elsa.Tenants.Options;
using Elsa.Tenants.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Tenants.Extensions;

/// <summary>
/// Service-collection extensions for tenancy status.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ITenancyStatus"/> from <see cref="TenantsOptions.IsEnabled"/> when it is not already registered.
    /// </summary>
    public static IServiceCollection TryAddTenancyStatus(this IServiceCollection services)
    {
        services.AddOptions<TenantsOptions>();
        services.TryAddSingleton<ITenancyStatus, OptionsTenancyStatus>();
        return services;
    }
}
