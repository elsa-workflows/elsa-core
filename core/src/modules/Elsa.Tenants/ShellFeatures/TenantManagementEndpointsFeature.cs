using CShells.FastEndpoints.Features;
using CShells.Features;
using Elsa.Platform.PackageManifest.Generator.Hints;
using Elsa.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Tenants.ShellFeatures;

/// <summary>
/// Enables tenant management endpoints.
/// </summary>
[ManifestFeatureCategory("Tenancy")]
[ManifestFeatureCategory("API")]
[ShellFeature(
    DisplayName = "Tenant Management Endpoints",
    Description = "Provides REST API endpoints for tenant management",
    DependsOn = [typeof(ElsaFastEndpointsFeature), typeof(TenantManagementFeature)])]
[UsedImplicitly]
public class TenantManagementEndpointsFeature : IFastEndpointsShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        // Implementing IFastEndpointsShellFeature is what maps this assembly's endpoints.
    }
}
