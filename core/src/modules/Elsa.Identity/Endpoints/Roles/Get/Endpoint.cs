using Elsa.Common.Multitenancy;
using Elsa.Authorization;
using Elsa.Abstractions;
using Elsa.Identity.Contracts;
using Elsa.Identity.Endpoints.Roles.List;
using JetBrains.Annotations;

namespace Elsa.Identity.Endpoints.Roles.Get;

/// <summary>
/// An endpoint that returns one role.
/// </summary>
[PublicAPI]
internal class Get(IRoleStore roleStore, ITenantAccessor tenantAccessor) : ElsaEndpointWithoutRequest<RoleSummary>
{
    /// <inheritdoc />
    public override void Configure()
    {
        Get("/identity/roles/{id}");
        RequirePermission(Elsa.Identity.Permissions.IdentityPermissions.Roles, CoreVerbs.View);
    }

    /// <inheritdoc />
    public override async Task HandleAsync(CancellationToken cancellationToken)
    {
        var id = Route<string>("id")!;

        var role = await roleStore.FindAsync(new()
        {
            Id = id,
            TenantId = tenantAccessor.TenantId
        }, cancellationToken);

        if (role == null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        await Send.OkAsync(new RoleSummary(role.Id, role.Name, role.Permissions, role.TenantId), cancellationToken);
    }
}
