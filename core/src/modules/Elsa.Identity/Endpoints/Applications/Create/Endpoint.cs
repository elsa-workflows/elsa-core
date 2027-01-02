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

        try
        {
            await IdentityNameUniqueness.EnsureApplicationNameAvailableAsync(applicationStore, tenantAccessor, name, cancellationToken);
            var response = await CreateApplicationAsync(request, name, cancellationToken);
            await Send.OkAsync(response, cancellationToken);
        }
        catch (DuplicateIdentityException)
        {
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, cancellationToken);
        }
        catch (UniqueKeyConstraintViolationException)
        {
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, cancellationToken);
        }
    }

    private async Task<Response> CreateApplicationAsync(Request request, string name, CancellationToken cancellationToken)
    {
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

        await applicationStore.SaveAsync(application, cancellationToken);

        return new Response(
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
    }
}
