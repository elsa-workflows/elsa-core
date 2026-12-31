using CShells.FastEndpoints.Features;
using CShells.Features;
using Elsa.Common.Serialization;
using Elsa.Extensions;
using Elsa.ShellFeatures;
using Elsa.UserTasks.Extensions;
using Elsa.UserTasks.Models;
using Elsa.UserTasks.Options;
using Elsa.Workflows.Management.Extensions;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.UserTasks.ShellFeatures;

[ShellFeature(
    DisplayName = "User Tasks",
    Description = "Provides identity-neutral, workflow-bound human tasks.",
    DependsOn = [typeof(ElsaFastEndpointsFeature)])]
[UsedImplicitly]
public sealed class UserTasksFeature : IFastEndpointsShellFeature
{
    public string DefaultTenantId { get; set; } = "";
    public string DefaultProvider { get; set; } = "default";

    /// <summary>
    /// Role names that still grant user-task manager standing.
    /// </summary>
    /// <remarks>
    /// Role-name manager mapping is deprecated. Grant the <c>user-tasks:supervise</c> permission instead.
    /// <see langword="null"/> leaves <see cref="UserTasksOptions.ManagerRoles"/> as configured, which
    /// defaults to <c>user-tasks:manager</c> so existing setups keep working. Set this to empty to opt out now;
    /// the default will become empty in a future release.
    /// </remarks>
    public ICollection<string>? ManagerRoles { get; set; }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddUserTasksServices(options =>
        {
            options.DefaultTenantId = DefaultTenantId;
            options.DefaultProvider = DefaultProvider;
            if (ManagerRoles is not null)
            {
                options.ManagerRoles = ManagerRoles;
            }
        });

        services.AddActivitiesFrom<UserTasksFeature>();
        services.AddVariableTypeAndAlias<UserTaskResult>(nameof(UserTaskResult), "User Tasks");
        services.Configure<SerializationTypeOptions>(options =>
        {
            options.AddTypeAlias<UserTaskMaterialization>();
        });
    }
}
