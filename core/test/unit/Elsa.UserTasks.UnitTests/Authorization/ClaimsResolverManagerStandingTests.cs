using System.Security.Claims;
using Elsa.UserTasks.Options;
using Elsa.UserTasks.Permissions;
using Elsa.UserTasks.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UserTasksShellFeature = Elsa.UserTasks.ShellFeatures.UserTasksFeature;

namespace Elsa.UserTasks.UnitTests.Authorization;

public class ClaimsResolverManagerStandingTests
{
    [Fact]
    public async Task DefaultOptions_PrincipalInDefaultManagerRoleWithoutPermission_IsManager()
    {
        // Arrange
        var resolver = CreateResolver();
        var principal = CreatePrincipal(roles: ["user-tasks:manager"]);

        // Act
        var actor = await resolver.ResolveAsync(principal);

        // Assert
        Assert.True(actor!.IsManager);
    }

    [Fact]
    public async Task EmptyManagerRoles_PrincipalInDefaultManagerRoleWithoutPermission_IsNotManager()
    {
        // Arrange
        var resolver = CreateResolver(new UserTasksOptions { ManagerRoles = [] });
        var principal = CreatePrincipal(roles: ["user-tasks:manager"]);

        // Act
        var actor = await resolver.ResolveAsync(principal);

        // Assert
        Assert.False(actor!.IsManager);
    }

    [Fact]
    public async Task SupervisePermissionAlone_AlwaysGrantsManagerStanding()
    {
        // Arrange
        var resolver = CreateResolver(new UserTasksOptions { ManagerRoles = [] });
        var principal = CreatePrincipal(permissions: ["user-tasks:supervise"]);

        // Act
        var actor = await resolver.ResolveAsync(principal);

        // Assert
        Assert.True(actor!.IsManager);
        Assert.True(actor.HasPermission(UserTasksResourcePermissions.UserTasks, UserTaskVerbs.Supervise));
    }

    [Fact]
    public async Task CustomConfiguredRoleName_GrantsManagerStanding()
    {
        // Arrange
        var resolver = CreateResolver(new UserTasksOptions { ManagerRoles = ["approvers"] });
        var principal = CreatePrincipal(roles: ["approvers"]);

        // Act
        var actor = await resolver.ResolveAsync(principal);

        // Assert
        Assert.True(actor!.IsManager);
    }

    [Fact]
    public async Task NeitherRoleNorPermission_IsNotManager()
    {
        // Arrange
        var resolver = CreateResolver();
        var principal = CreatePrincipal();

        // Act
        var actor = await resolver.ResolveAsync(principal);

        // Assert
        Assert.False(actor!.IsManager);
    }

    [Fact]
    public async Task PermissionAndRole_IsManager()
    {
        // Arrange
        var resolver = CreateResolver();
        var principal = CreatePrincipal(roles: ["user-tasks:manager"], permissions: ["user-tasks:supervise"]);

        // Act
        var actor = await resolver.ResolveAsync(principal);

        // Assert
        Assert.True(actor!.IsManager);
        Assert.True(actor.HasPermission(UserTasksResourcePermissions.UserTasks, UserTaskVerbs.Supervise));
    }

    [Fact]
    public void ShellFeature_NullManagerRoles_LeavesHostConfiguredEmptyCollection()
    {
        // Arrange
        var services = new ServiceCollection();
        services.Configure<UserTasksOptions>(options => options.ManagerRoles = []);
        var feature = new UserTasksShellFeature();

        // Act
        feature.ConfigureServices(services);
        using var serviceProvider = services.BuildServiceProvider();

        // Assert
        Assert.Empty(serviceProvider.GetRequiredService<IOptions<UserTasksOptions>>().Value.ManagerRoles);
    }

    [Fact]
    public void ShellFeature_SetManagerRoles_AppliesThem()
    {
        // Arrange
        var services = new ServiceCollection();
        var feature = new UserTasksShellFeature { ManagerRoles = ["approvers"] };

        // Act
        feature.ConfigureServices(services);
        using var serviceProvider = services.BuildServiceProvider();

        // Assert
        Assert.Equal(["approvers"], serviceProvider.GetRequiredService<IOptions<UserTasksOptions>>().Value.ManagerRoles);
    }

    private static DefaultClaimsIdentityResolver CreateResolver(UserTasksOptions? options = null) =>
        new(Microsoft.Extensions.Options.Options.Create(options ?? new UserTasksOptions()));

    private static ClaimsPrincipal CreatePrincipal(string[]? roles = null, string[]? permissions = null)
    {
        var claims = new List<Claim> { new("sub", "user-1") };

        if (roles is not null)
        {
            claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        }

        if (permissions is not null)
        {
            claims.AddRange(permissions.Select(permission => new Claim("permissions", permission)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }
}
