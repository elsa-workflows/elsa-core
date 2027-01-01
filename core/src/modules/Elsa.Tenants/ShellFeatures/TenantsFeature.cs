using CShells.Features;
using Elsa.Common.Multitenancy;
using Elsa.Tenants.Mediator.Tasks;
using Elsa.Tenants.Options;
using Elsa.Tenants.Services;
using Elsa.Platform.PackageManifest.Generator.Hints;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Tenants.ShellFeatures;

/// <summary>
/// Configures multi-tenancy features.
/// </summary>
[ManifestFeatureCategory("Tenancy")]
[ShellFeature(
    DisplayName = "Tenants",
    Description = "Provides multi-tenancy capabilities for workflows")]
[UsedImplicitly]
public class TenantsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        // Shell Tenants on this line does not set TenantsOptions.IsEnabled. Register tenancy status
        // independently so an installed Tenants module still counts as tenancy on.
        services.AddSingleton<ITenancyStatus, InstalledTenancyStatus>();

        services
            .AddHostedService<SetupMediatorPipelines>()
            .AddScoped<DefaultTenantResolverPipelineInvoker>()
            .AddScoped<ITenantResolverPipelineInvoker>(services => services.GetRequiredService<DefaultTenantResolverPipelineInvoker>())
            .AddScoped<ITenantRequestHints>(services => services.GetRequiredService<DefaultTenantResolverPipelineInvoker>())
            .AddScoped<ITenantResolver, DefaultTenantResolver>();
    }
}

