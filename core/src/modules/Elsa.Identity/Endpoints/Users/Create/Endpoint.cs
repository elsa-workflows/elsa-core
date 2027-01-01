using Elsa.Authorization;
using Elsa.Abstractions;
using Elsa.Identity.Contracts;
using Elsa.Identity.Models;
using Elsa.Identity.Permissions;
using Elsa.Workflows.Exceptions;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;

namespace Elsa.Identity.Endpoints.Users.Create;

/// <summary>
/// An endpoint that creates a new user.
/// </summary>
[PublicAPI]
internal class Create(IUserManager userManager, IRoleAuthorizationService roleAuthorizationService) : ElsaEndpoint<Request, Response>
{
    /// <inheritdoc />
    public override void Configure()
    {
        Post("/identity/users");
        RequirePermission(IdentityPermissions.Users, CoreVerbs.Create);
    }

    /// <inheritdoc />
    public override async Task HandleAsync(Request request, CancellationToken cancellationToken)
    {
        if (!await roleAuthorizationService.CanAssignRolesAsync(User, request.Roles, cancellationToken))
        {
            await Send.ForbiddenAsync(cancellationToken);
            return;
        }

        CreateUserResult result;
        try
        {
            result = await userManager.CreateUserAsync(
                request.Name,
                request.Password,
                request.Roles,
                cancellationToken);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, cancellationToken);
            return;
        }
        catch (UniqueKeyConstraintViolationException)
        {
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, cancellationToken);
            return;
        }

        await Send.OkAsync(Response.FromResult(result), cancellationToken);
    }
}
