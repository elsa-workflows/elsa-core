using System.Reflection;
using Elsa.Authorization;
using Elsa.Permissions;

namespace Elsa.Agents.Api.UnitTests;

/// <summary>
/// The Agents API's permission descriptors must reach the permission catalog (#8800). The registry
/// discovers providers by convention from the loaded Elsa assemblies, so the test composes it the same
/// way a host does: by scanning the Agents.Api assembly for <see cref="IPermissionDescriptorProvider"/>
/// implementations. Before the fix the assembly contributed none, and the endpoint permissions were
/// legacy strings that never reached the catalog.
/// </summary>
/// <remarks>
/// The resources and verbs below are spelled out rather than referenced from the module's constants:
/// they pin the exact strings the endpoints have always required, which existing roles grant verbatim.
/// </remarks>
public class AgentPermissionCatalogTests
{
    private static IPermissionDescriptorRegistry RegistryFromAssembly()
    {
        var providerTypes = typeof(Elsa.Agents.Api.Endpoints.Agents.List.Endpoint).Assembly
            .GetTypes()
            .Where(x => x is { IsClass: true, IsAbstract: false } && typeof(IPermissionDescriptorProvider).IsAssignableFrom(x))
            .ToArray();

        Assert.True(
            providerTypes.Length > 0,
            "Elsa.Agents.Api declares no IPermissionDescriptorProvider, so its permissions are invisible to the catalog.");

        var providers = providerTypes.Select(x => (IPermissionDescriptorProvider)Activator.CreateInstance(x)!);

        return new DefaultPermissionDescriptorRegistry(providers);
    }

    [Fact]
    public void CatalogDescribesTheAgentsResources()
    {
        var registry = RegistryFromAssembly();

        var agents = registry.Find("ai/agents");
        Assert.NotNull(agents);
        Assert.True(agents.Verified, "The Agents descriptor must be declared, not auto-registered as an implicit gap.");
        Assert.Equal(["read", "write", "delete", "invoke"], agents.SupportedVerbs);
        Assert.Equal(["read", "invoke"], agents.NonCoreVerbs);

        var skills = registry.Find("ai/skills");
        Assert.NotNull(skills);
        Assert.Equal(["read"], skills.SupportedVerbs);
    }

    [Fact]
    public void EveryEndpointPermissionIsCoveredByAWildcardAiGrant()
    {
        var registry = RegistryFromAssembly();

        // The strings the endpoints have always required; a role granting ai/*:* must reach every one.
        var endpointPermissions = new[]
        {
            "ai/agents:read", "ai/agents:write", "ai/agents:delete", "ai/agents:invoke", "ai/skills:read",
        };

        // A wildcard grant is stored as '{pattern}:*', so ai/* reaches the evaluator as ai/*:*.
        Assert.True(Permission.TryParse("ai/*:*", out var wildcardGrant));

        foreach (var endpointPermission in endpointPermissions)
        {
            Assert.True(
                Permission.TryParse(endpointPermission, out var required),
                $"{endpointPermission} is not a well-formed permission.");
            Assert.NotNull(registry.Find(required.Resource));
            Assert.True(
                registry.Find(required.Resource)!.Supports(required.Verb),
                $"The catalog does not declare the verb {required.Verb} on {required.Resource}.");
            Assert.True(
                PermissionMatcher.Satisfies(wildcardGrant, required),
                $"A wildcard grant ai/*:* must authorize {endpointPermission}.");
        }
    }

    [Fact]
    public void ExactLegacyGrantsKeepAuthorizing()
    {
        // Roles that already hold the exact strings must keep working after the migration to the
        // catalog-based evaluator, which parses the same claims.
        Assert.True(Permission.TryParse("ai/agents:read", out var granted));
        Assert.True(PermissionMatcher.Satisfies(granted, new Permission("ai/agents", "read")));
        Assert.False(PermissionMatcher.Satisfies(granted, new Permission("ai/agents", "delete")));
    }
}
