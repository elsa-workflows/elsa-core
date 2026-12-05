using CShells.Features;
using Elsa.ServiceBus.Rebus.Handlers;
using Elsa.ServiceBus.Rebus.Services;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Config;

namespace Elsa.ServiceBus.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that dispatches stimuli to the Rebus work queue, where exactly one instance of the shell delivers each one.
/// </summary>
/// <remarks>
/// <see cref="RebusStimulusDispatcher"/> replaces the runtime's stimulus dispatcher. Pausing the work bus at drain start also
/// pauses stimulus delivery.
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus Stimulus Dispatcher",
    Description = "Dispatches stimuli to the work queue, so one instance delivers each stimulus",
    DependsOn = [typeof(WorkflowRuntimeFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusStimulusDispatcherFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusHandler<DispatchStimulusRequestHandler>();

        // This feature depends on the runtime feature, so its registration comes later and wins.
        services.AddScoped<IStimulusDispatcher, RebusStimulusDispatcher>();
    }
}
