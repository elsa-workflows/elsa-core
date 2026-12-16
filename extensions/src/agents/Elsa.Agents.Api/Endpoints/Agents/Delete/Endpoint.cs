using Elsa.Abstractions;
using Elsa.Agents.Api.Permissions;
using Elsa.Agents.Persistence.Contracts;
using JetBrains.Annotations;

namespace Elsa.Agents.Api.Endpoints.Agents.Delete;

/// <summary>
/// Deletes an Agent.
/// </summary>
[UsedImplicitly]
public class Endpoint(IAgentManager agentManager) : ElsaEndpoint<Request>
{
    /// <inheritdoc />
    public override void Configure()
    {
        Delete("/ai/agents/{id}");
        RequirePermission(AgentResourcePermissions.Agents, AgentResourcePermissions.Delete);
    }

    /// <inheritdoc />
    public override async Task HandleAsync(Request req, CancellationToken ct)
    {
        var entity = await agentManager.GetAsync(req.Id, ct);
        
        if(entity == null)
        {
            await Send.NotFoundAsync(ct);
            return;
        }
        
        await agentManager.DeleteAsync(entity, ct);
    }
}