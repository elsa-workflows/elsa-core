using CShells.Features;
using Elsa.Alterations.Core.Contracts;
using Elsa.Alterations.Rebus.Handlers;
using Elsa.Alterations.Rebus.Services;
using Elsa.Alterations.ShellFeatures;
using Elsa.ServiceBus.Rebus.ShellFeatures;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Rebus.Config;

namespace Elsa.Alterations.Rebus.ShellFeatures;

/// <summary>
/// Shell feature that dispatches alteration jobs to the Rebus work queue, where exactly one instance of the shell runs each one.
/// </summary>
/// <remarks>
/// <see cref="RebusAlterationJobDispatcher"/> replaces the alterations feature's default dispatcher, which runs jobs in memory.
/// Pausing the work bus at drain start also pauses alteration jobs. Nothing is broadcast: like the MassTransit integration, jobs
/// go to one queue and are handled by one consumer.
/// </remarks>
[ShellFeature(
    DisplayName = "Rebus Alterations",
    Description = "Dispatches alteration jobs to the work queue, so one instance runs each job",
    DependsOn = [typeof(AlterationsFeature), typeof(RebusFeature)])]
[UsedImplicitly]
public class RebusAlterationsFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddRebusHandler<RunAlterationJobHandler>();

        // This feature depends on the alterations feature, so its registration comes later and wins.
        services.AddScoped<IAlterationJobDispatcher, RebusAlterationJobDispatcher>();
    }
}
