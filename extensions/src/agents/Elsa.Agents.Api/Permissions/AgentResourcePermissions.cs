using Elsa.Authorization;
using Elsa.Permissions;
using JetBrains.Annotations;

namespace Elsa.Agents.Api.Permissions;

/// <summary>
/// Stable resource names and verbs for the Agents API. Endpoints reference these constants rather than
/// string literals, and the descriptors below are declared alongside them so the two cannot drift.
/// </summary>
public static class AgentResourcePermissions
{
    /// <summary>Agents managed through the Agents API.</summary>
    public const string Agents = "ai/agents";
    /// <summary>Skills available to agents.</summary>
    public const string Skills = "ai/skills";

    /// <summary>Read, list, or inspect agents and skills.</summary>
    public const string Read = "read";
    /// <summary>Create or modify agents.</summary>
    public const string Write = "write";
    /// <summary>Remove agents.</summary>
    public const string Delete = "delete";
    /// <summary>Run an agent against a live system.</summary>
    public const string Invoke = "invoke";
}

/// <summary>Contributes the Agents API resources to the permission catalog.</summary>
[UsedImplicitly]
public sealed class AgentResourcePermissionsDescriptorProvider : IPermissionDescriptorProvider
{
    /// <inheritdoc />
    public IEnumerable<PermissionDescriptor> GetDescriptors() =>
    [
        new(
            AgentResourcePermissions.Agents,
            [AgentResourcePermissions.Read, AgentResourcePermissions.Write, AgentResourcePermissions.Delete, AgentResourcePermissions.Invoke],
            "AI agents",
            "Manage and invoke AI agents.",
            "AI"),
        new(
            AgentResourcePermissions.Skills,
            [AgentResourcePermissions.Read],
            "AI skills",
            "Browse the skills available to agents.",
            "AI"),
    ];
}
