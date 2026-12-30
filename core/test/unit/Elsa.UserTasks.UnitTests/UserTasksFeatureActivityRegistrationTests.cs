using Elsa.Common.Serialization;
using Elsa.Extensions;
using Elsa.UserTasks.Models;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UserTask = Elsa.UserTasks.Activities.UserTask;
using UserTasksShellFeature = Elsa.UserTasks.ShellFeatures.UserTasksFeature;

namespace Elsa.UserTasks.UnitTests;

/// <summary>
/// Enabling the User Tasks module makes its <see cref="UserTask"/> activity available to workflows, so a host never
/// has to register the activity by hand. Regression for elsa-workflows/elsa-core#8915.
/// </summary>
public sealed class UserTasksFeatureActivityRegistrationTests
{
    private const string UserTaskTypeName = "Elsa.UserTask";

    [Fact(DisplayName = "UseUserTasks registers the UserTask activity")]
    public async Task UseUserTasks_RegistersTheUserTaskActivity()
    {
        var services = new ServiceCollection();
        services.AddElsa(elsa => elsa.UseUserTasks());
        await using var serviceProvider = services.BuildServiceProvider();

        await serviceProvider.GetRequiredService<IActivityRegistryPopulator>().PopulateRegistryAsync();

        var descriptor = serviceProvider.GetRequiredService<IActivityRegistry>().Find(UserTaskTypeName);
        Assert.Equal(typeof(UserTask), descriptor?.ClrType);
    }

    [Fact(DisplayName = "The User Tasks shell feature registers the UserTask activity")]
    public void UserTasksShellFeature_RegistersTheUserTaskActivity()
    {
        var services = new ServiceCollection();
        new UserTasksShellFeature().ConfigureServices(services);
        using var serviceProvider = services.BuildServiceProvider();

        var activityTypes = serviceProvider.GetRequiredService<IOptions<ManagementOptions>>().Value.ActivityTypes;
        Assert.Contains(typeof(UserTask), activityTypes);
    }

    [Fact(DisplayName = "UseUserTasks registers a UserTaskMaterialization type alias")]
    public void UseUserTasks_RegistersUserTaskMaterializationTypeAlias()
    {
        var services = new ServiceCollection();
        services.AddElsa(elsa => elsa.UseUserTasks());
        using var serviceProvider = services.BuildServiceProvider();

        var aliases = serviceProvider.GetRequiredService<IOptions<SerializationTypeOptions>>().Value;
        var alias = Assert.Contains(typeof(UserTaskMaterialization), aliases.TypeAliasDictionary);
        Assert.Equal(nameof(UserTaskMaterialization), alias);
    }

    [Fact(DisplayName = "The User Tasks shell feature registers a UserTaskMaterialization type alias")]
    public void UserTasksShellFeature_RegistersUserTaskMaterializationTypeAlias()
    {
        var services = new ServiceCollection();
        new UserTasksShellFeature().ConfigureServices(services);
        using var serviceProvider = services.BuildServiceProvider();

        var aliases = serviceProvider.GetRequiredService<IOptions<SerializationTypeOptions>>().Value;
        var alias = Assert.Contains(typeof(UserTaskMaterialization), aliases.TypeAliasDictionary);
        Assert.Equal(nameof(UserTaskMaterialization), alias);
    }

    [Fact(DisplayName = "UseUserTasks registers the UserTaskResult variable type and alias")]
    public void UseUserTasks_RegistersUserTaskResultVariableTypeAndAlias()
    {
        var services = new ServiceCollection();
        services.AddElsa(elsa => elsa.UseUserTasks());
        using var serviceProvider = services.BuildServiceProvider();

        var descriptor = Assert.Single(
            serviceProvider.GetRequiredService<IOptions<ManagementOptions>>().Value.VariableDescriptors,
            x => x.Type == typeof(UserTaskResult));
        Assert.Equal("User Tasks", descriptor.Category);

        var aliases = serviceProvider.GetRequiredService<IOptions<SerializationTypeOptions>>().Value;
        var alias = Assert.Contains(typeof(UserTaskResult), aliases.TypeAliasDictionary);
        Assert.Equal(nameof(UserTaskResult), alias);
    }

    [Fact(DisplayName = "The User Tasks shell feature registers the UserTaskResult variable type and alias")]
    public void UserTasksShellFeature_RegistersUserTaskResultVariableTypeAndAlias()
    {
        var services = new ServiceCollection();
        new UserTasksShellFeature().ConfigureServices(services);
        using var serviceProvider = services.BuildServiceProvider();

        var descriptor = Assert.Single(
            serviceProvider.GetRequiredService<IOptions<ManagementOptions>>().Value.VariableDescriptors,
            x => x.Type == typeof(UserTaskResult));
        Assert.Equal("User Tasks", descriptor.Category);

        var aliases = serviceProvider.GetRequiredService<IOptions<SerializationTypeOptions>>().Value;
        var alias = Assert.Contains(typeof(UserTaskResult), aliases.TypeAliasDictionary);
        Assert.Equal(nameof(UserTaskResult), alias);
    }

    [Fact(DisplayName = "The UserTask descriptor exposes ActionDefinitions with the user-task-actions UI hint")]
    public async Task UserTaskDescriptor_ExposesActionDefinitionsWithTheActionsUIHint()
    {
        var services = new ServiceCollection();
        services.AddElsa(elsa => elsa.UseUserTasks());
        await using var serviceProvider = services.BuildServiceProvider();

        await serviceProvider.GetRequiredService<IActivityRegistryPopulator>().PopulateRegistryAsync();

        var descriptor = serviceProvider.GetRequiredService<IActivityRegistry>().Find(UserTaskTypeName);
        var input = Assert.Single(descriptor!.Inputs, x => x.Name == nameof(UserTask.ActionDefinitions));
        // The literal is the wire contract with the Studio, so it is deliberately not a shared constant.
        Assert.Equal("user-task-actions", input.UIHint);
        Assert.Equal("Literal", input.DefaultSyntax);
        Assert.True(input.IsWrapped);
    }
}
