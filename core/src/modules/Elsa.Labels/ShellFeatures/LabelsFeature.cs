using CShells.FastEndpoints.Features;
using CShells.Features;
using Elsa.Common.ShellFeatures;
using Elsa.Extensions;
using Elsa.Labels.Contracts;
using Elsa.Labels.Entities;
using Elsa.Labels.Services;
using Elsa.Platform.PackageManifest.Generator.Hints;
using Elsa.ShellFeatures;
using Elsa.Workflows.Management;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Labels.ShellFeatures;

/// <summary>
/// Enables functionality to tag workflows with labels.
/// </summary>
[ManifestFeatureCategory("Labels")]
[ShellFeature(
    DisplayName = "Labels",
    Description = "Enables functionality to tag workflows with labels",
    DependsOn = [typeof(ElsaFastEndpointsFeature), typeof(MediatorFeature)])]
[UsedImplicitly]
public class LabelsFeature : IFastEndpointsShellFeature
{
    /// <summary>
    /// A delegate that provides an instance of an implementation of <see cref="ILabelStore"/>.
    /// </summary>
    public Func<IServiceProvider, ILabelStore> LabelStore { get; set; } = sp => sp.GetRequiredService<InMemoryLabelStore>();

    /// <summary>
    /// A delegate that provides an instance of an implementation of <see cref="IWorkflowDefinitionLabelStore"/>.
    /// </summary>
    public Func<IServiceProvider, IWorkflowDefinitionLabelStore> WorkflowDefinitionLabelStore { get; set; } = sp => sp.GetRequiredService<InMemoryWorkflowDefinitionLabelStore>();

    public void ConfigureServices(IServiceCollection services)
    {
        services
            .AddMemoryStore<Label, InMemoryLabelStore>()
            .AddMemoryStore<WorkflowDefinitionLabel, InMemoryWorkflowDefinitionLabelStore>()
            .AddScoped(LabelStore)
            .AddScoped(WorkflowDefinitionLabelStore)
            .AddScoped<IWorkflowDefinitionFilterProvider, WorkflowDefinitionLabelFilterProvider>();

        services.AddNotificationHandlersFrom(GetType());
    }
}

