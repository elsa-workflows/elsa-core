using Elsa.Authorization;
using Elsa.Abstractions;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Exceptions;
using Elsa.Identity.Models;
using Elsa.Identity.Services;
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
        string id;
        string clientId;
        string clientSecret;
        HashedSecret hashedClientSecret;
        string apiKey;
        HashedSecret hashedApiKey;
        Application application;

        try
        {
            await IdentityNameUniqueness.EnsureApplicationNameAvailableAsync(applicationStore, tenantAccessor, name, cancellationToken);

            id = identityGenerator.GenerateId();
            clientId = await clientIdGenerator.GenerateAsync(cancellationToken);
            clientSecret = secretGenerator.Generate();
            hashedClientSecret = secretHasher.HashSecret(clientSecret);
            apiKey = apiKeyGenerator.Generate(clientId);
            hashedApiKey = secretHasher.HashSecret(apiKey);

            application = new Application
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

            await applicationStore.SaveAsync(application, cancellationToken);
        }
        catch (DuplicateIdentityException)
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
}
