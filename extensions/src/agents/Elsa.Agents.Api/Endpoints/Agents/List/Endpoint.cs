using Elsa.Abstractions;
using Elsa.Agents.Api.Permissions;
using Elsa.Extensions;
using Elsa.Agents.Persistence.Contracts;
using Elsa.Models;
using JetBrains.Annotations;

namespace Elsa.Agents.Api.Endpoints.Agents.List;

/// <summary>
/// Lists all agents.
/// </summary>
[UsedImplicitly]
public class Endpoint(IAgentManager agentManager) : ElsaEndpointWithoutRequest<ListResponse<AgentModel>>
{
    /// <inheritdoc />
    public override void Configure()
    {
        Get("/ai/agents");
        RequirePermission(AgentResourcePermissions.Agents, AgentResourcePermissions.Read);
    }

    /// <inheritdoc />
    public override async Task<ListResponse<AgentModel>> ExecuteAsync(CancellationToken ct)
    {
        var entities = await agentManager.ListAsync(ct);
        var models = entities.Select(x => x.ToModel()).ToList();
        return new(models);
    }
}