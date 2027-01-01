using CShells.Features;
using Elsa.Tenants.Extensions;
using Elsa.Workflows.Management.Stores;
using Elsa.Platform.PackageManifest.Generator.Hints;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Management.ShellFeatures;

/// <summary>
/// Configures workflow definition storage.
/// </summary>
[ManifestFeatureCategory("Workflows")]
[ShellFeature(
    DisplayName = "Workflow Definitions",
    Description = "Manages workflow definitions and their storage")]
[UsedImplicitly]
public class WorkflowDefinitionsFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.TryAddTenancyStatus();
        services.AddScoped<IWorkflowDefinitionStore, MemoryWorkflowDefinitionStore>();
    }
}
