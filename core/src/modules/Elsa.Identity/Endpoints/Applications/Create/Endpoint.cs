using Elsa.Authorization;
using Elsa.Abstractions;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Workflows;
using Elsa.Workflows.Exceptions;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;

namespace Elsa.Identity.Endpoints.Applications.Create;

/// <summary>
/// Creates a new application with roles the caller is authorized to assign.
/// </summary>
[PublicAPI]
internal class Create(
    IIdentityGenerator identityGenerator,
    IClientIdGenerator clientIdGenerator,
    ISecretGenerator secretGenerator,
    IApiKeyGenerator apiKeyGenerator,
    ISecretHasher secretHasher,
    IApplicationStore applicationStore,
    IRoleAuthorizationService roleAuthorizationService,
    ITenantAccessor tenantAccessor)
    : ElsaEndpoint<Request, Response>
{
    /// <inheritdoc />
    public override void Configure()
    {
        Post("/identity/applications");
        RequirePermission(Elsa.Identity.Permissions.IdentityPermissions.Applications, CoreVerbs.Create);
    }

    /// <inheritdoc />
    public override async Task HandleAsync(Request request, CancellationToken cancellationToken)
    {
        if (!await roleAuthorizationService.CanAssignRolesAsync(User, request.Roles, cancellationToken))
        {
            await Send.ForbiddenAsync(cancellationToken);
            return;
        }

        var name = request.Name.Trim();
        if (await FindSameNamedApplicationAsync(name, cancellationToken) is not null)
        {
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, cancellationToken);
            return;
        }

        var id = identityGenerator.GenerateId();
        var clientId = await clientIdGenerator.GenerateAsync(cancellationToken);
        var clientSecret = secretGenerator.Generate();
        var hashedClientSecret = secretHasher.HashSecret(clientSecret);
        var apiKey = apiKeyGenerator.Generate(clientId);
        var hashedApiKey = secretHasher.HashSecret(apiKey);

        var application = new Application
        {
            Id = id,
            ClientId = clientId,
            HashedClientSecret = hashedClientSecret.EncodeSecret(),
            HashedClientSecretSalt = hashedClientSecret.EncodeSalt(),
            Name = name,
            HashedApiKey = hashedApiKey.EncodeSecret(),
            HashedApiKeySalt = hashedApiKey.EncodeSalt(),
            Roles = request.Roles ?? new List<string>()
        };

        try
        {
            await applicationStore.SaveAsync(application, cancellationToken);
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

        var response = new Response(
            id, 
            application.Name, 
            application.Roles, 
            clientId,
            clientSecret,
            apiKey,
            hashedApiKey.EncodeSecret(),
            hashedApiKey.EncodeSalt(),
            hashedClientSecret.EncodeSecret(),
            hashedClientSecret.EncodeSalt());
        
        await Send.OkAsync(response, cancellationToken);
    }

    /// <summary>
    /// Finds an application whose name matches <paramref name="name"/> exactly and would collide with the
    /// application being created. A named tenant sees its own rows and <c>*</c> rows. Creating a <c>*</c>
    /// application looks across every tenant.
    /// </summary>
    private async Task<Application?> FindSameNamedApplicationAsync(string name, CancellationToken cancellationToken)
    {
        var applications = await applicationStore.FindManyAsync(new ApplicationFilter
        {
            Name = name,
            TenantAgnostic = tenantAccessor.TenantId == Tenant.AgnosticTenantId
        }, cancellationToken);
        return applications.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.Ordinal));
    }
}
