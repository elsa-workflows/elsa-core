using System.Security.Claims;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Exceptions;
using Elsa.Identity.Models;
using Elsa.Identity.Providers;
using Elsa.Identity.Services;
using Elsa.Mediator.Contracts;
using Elsa.Permissions;
using Elsa.Testing.Shared.Multitenancy;
using Elsa.UnitTests.Shared;
using Elsa.Workflows;
using Elsa.Workflows.Exceptions;
using FastEndpoints;
using Microsoft.AspNetCore.Http;
using NSubstitute;

using CreateApplicationEndpoint = Elsa.Identity.Endpoints.Applications.Create.Create;
using CreateApplicationRequest = Elsa.Identity.Endpoints.Applications.Create.Request;
using CreateRoleEndpoint = Elsa.Identity.Endpoints.Roles.Create.Create;
using CreateRoleRequest = Elsa.Identity.Endpoints.Roles.Create.Request;
using CreateUserEndpoint = Elsa.Identity.Endpoints.Users.Create.Create;
using CreateUserRequest = Elsa.Identity.Endpoints.Users.Create.Request;

namespace Elsa.Identity.UnitTests.Endpoints;

[Collection(nameof(FastEndpointsCollection))]
public class CreateIdentityConflictTests
{
    [Fact]
    public void DuplicateIdentityExceptionDerivesFromInvalidOperationException()
    {
        var exception = new DuplicateIdentityException("dup");

        Assert.IsAssignableFrom<InvalidOperationException>(exception);
    }

    [Fact]
    public async Task UsersCreateMapsDuplicateIdentityExceptionWithoutAlreadyExistsTextToConflict()
    {
        var userManager = Substitute.For<IUserManager>();
        userManager.CreateUserAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<ICollection<string>?>(), Arg.Any<CancellationToken>())
            .Returns<CreateUserResult>(_ => throw new DuplicateIdentityException("Duplicate identity."));
        var endpoint = CreateUsersEndpoint(userManager);

        await endpoint.HandleAsync(new CreateUserRequest { Name = "alice" }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task UsersCreateMapsUniqueKeyConstraintViolationToConflict()
    {
        var userManager = Substitute.For<IUserManager>();
        userManager.CreateUserAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<ICollection<string>?>(), Arg.Any<CancellationToken>())
            .Returns<CreateUserResult>(_ => throw new UniqueKeyConstraintViolationException("Constraint violation", new Exception()));
        var endpoint = CreateUsersEndpoint(userManager);

        await endpoint.HandleAsync(new CreateUserRequest { Name = "alice" }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task UsersCreateDoesNotMapUnrelatedInvalidOperationExceptionToConflict()
    {
        var userManager = Substitute.For<IUserManager>();
        userManager.CreateUserAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<ICollection<string>?>(), Arg.Any<CancellationToken>())
            .Returns<CreateUserResult>(_ => throw new InvalidOperationException("Some unrelated resource already exists."));
        var endpoint = CreateUsersEndpoint(userManager);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            endpoint.HandleAsync(new CreateUserRequest { Name = "alice" }, CancellationToken.None));
    }

    [Fact]
    public async Task ApplicationsCreateMapsDuplicateIdentityExceptionWithoutAlreadyExistsTextToConflict()
    {
        var applicationStore = Substitute.For<IApplicationStore>();
        applicationStore.FindManyAsync(Arg.Any<ApplicationFilter>(), Arg.Any<CancellationToken>()).Returns([]);
        applicationStore.SaveAsync(Arg.Any<Application>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new DuplicateIdentityException("Duplicate identity."));
        var endpoint = CreateApplicationsEndpoint(applicationStore);

        await endpoint.HandleAsync(new CreateApplicationRequest { Name = "Studio" }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task ApplicationsCreateMapsUniqueKeyConstraintViolationToConflict()
    {
        var applicationStore = Substitute.For<IApplicationStore>();
        applicationStore.FindManyAsync(Arg.Any<ApplicationFilter>(), Arg.Any<CancellationToken>()).Returns([]);
        applicationStore.SaveAsync(Arg.Any<Application>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new UniqueKeyConstraintViolationException("Constraint violation", new Exception()));
        var endpoint = CreateApplicationsEndpoint(applicationStore);

        await endpoint.HandleAsync(new CreateApplicationRequest { Name = "Studio" }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task ApplicationsCreateDoesNotMapUnrelatedInvalidOperationExceptionToConflict()
    {
        var applicationStore = Substitute.For<IApplicationStore>();
        applicationStore.FindManyAsync(Arg.Any<ApplicationFilter>(), Arg.Any<CancellationToken>()).Returns([]);
        applicationStore.SaveAsync(Arg.Any<Application>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new InvalidOperationException("Some unrelated resource already exists."));
        var endpoint = CreateApplicationsEndpoint(applicationStore);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            endpoint.HandleAsync(new CreateApplicationRequest { Name = "Studio" }, CancellationToken.None));
    }

    [Fact]
    public async Task ApplicationsCreateMapsMemoryStoreDuplicateClientIdToConflict()
    {
        var tenantAccessor = new TestTenantAccessor("tenant-a");
        var applicationStore = new MemoryApplicationStore(new MemoryStore<Application>(), tenantAccessor);
        await applicationStore.SaveAsync(new Application
        {
            Id = "existing-app",
            Name = "Existing",
            ClientId = "duplicate-client-id",
            TenantId = "tenant-a",
            HashedApiKey = "",
            HashedApiKeySalt = "",
            HashedClientSecret = "",
            HashedClientSecretSalt = ""
        });
        var endpoint = CreateApplicationsEndpoint(applicationStore, tenantAccessor, clientId: "duplicate-client-id");

        await endpoint.HandleAsync(new CreateApplicationRequest { Name = "NewApp" }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task RolesCreateMapsDuplicateIdentityExceptionWithoutAlreadyExistsTextToConflict()
    {
        var roleManager = Substitute.For<IRoleManager>();
        roleManager.CreateRoleAsync(Arg.Any<string>(), Arg.Any<ICollection<string>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<CreateRoleResult>(_ => throw new DuplicateIdentityException("Duplicate identity."));
        var endpoint = CreateRolesEndpoint(roleManager);

        await endpoint.HandleAsync(new CreateRoleRequest { Name = "Operators", Permissions = ["workflows/*:view"] }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task RolesCreateMapsCrossTenantRoleIdDuplicateFromStoreToConflict()
    {
        var roleStore = Substitute.For<IRoleStore>();
        roleStore.FindAsync(Arg.Any<RoleFilter>(), Arg.Any<CancellationToken>()).Returns((Role?)null);
        roleStore.FindManyAsync(Arg.Any<RoleFilter>(), Arg.Any<CancellationToken>()).Returns([]);
        roleStore.SaveAsync(Arg.Any<Role>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new DuplicateIdentityException("A role with ID 'shared-id' already exists in another tenant."));
        var roleManager = new RoleManager(roleStore, new StoreBasedRoleProvider(roleStore), new TestTenantAccessor("tenant-b"), new GuidIdentityGenerator());
        var endpoint = CreateRolesEndpoint(roleManager);

        await endpoint.HandleAsync(new CreateRoleRequest { Id = "shared-id", Name = "Operators", Permissions = ["workflows/*:view"] }, CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, endpoint.HttpContext.Response.StatusCode);
    }

    [Fact]
    public async Task RolesCreateDoesNotMapUnrelatedInvalidOperationExceptionToConflict()
    {
        var roleManager = Substitute.For<IRoleManager>();
        roleManager.CreateRoleAsync(Arg.Any<string>(), Arg.Any<ICollection<string>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns<CreateRoleResult>(_ => throw new InvalidOperationException("Some unrelated resource already exists."));
        var endpoint = CreateRolesEndpoint(roleManager);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            endpoint.HandleAsync(new CreateRoleRequest { Name = "Operators", Permissions = ["workflows/*:view"] }, CancellationToken.None));
    }

    private static CreateUserEndpoint CreateUsersEndpoint(IUserManager userManager)
    {
        var roleAuthorization = Substitute.For<IRoleAuthorizationService>();
        roleAuthorization.CanAssignRolesAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return Factory.Create<CreateUserEndpoint>(context => context.Response.Body = new MemoryStream(), userManager, roleAuthorization);
    }

    private static CreateApplicationEndpoint CreateApplicationsEndpoint(
        IApplicationStore applicationStore,
        ITenantAccessor? tenantAccessor = null,
        string clientId = "client-1")
    {
        var identityGenerator = Substitute.For<IIdentityGenerator>();
        identityGenerator.GenerateId().Returns("app-1");
        var clientIdGenerator = Substitute.For<IClientIdGenerator>();
        clientIdGenerator.GenerateAsync(Arg.Any<CancellationToken>()).Returns(clientId);
        var secretGenerator = Substitute.For<ISecretGenerator>();
        secretGenerator.Generate().Returns("generated-secret");
        var apiKeyGenerator = Substitute.For<IApiKeyGenerator>();
        apiKeyGenerator.Generate(clientId).Returns("generated-key");
        var secretHasher = Substitute.For<ISecretHasher>();
        secretHasher.HashSecret(Arg.Any<string>()).Returns(new HashedSecret([1], [2]));
        var roleAuthorization = Substitute.For<IRoleAuthorizationService>();
        roleAuthorization.CanAssignRolesAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<IEnumerable<string>?>(), Arg.Any<CancellationToken>())
            .Returns(true);

        return Factory.Create<CreateApplicationEndpoint>(
            context => context.Response.Body = new MemoryStream(),
            identityGenerator,
            clientIdGenerator,
            secretGenerator,
            apiKeyGenerator,
            secretHasher,
            applicationStore,
            roleAuthorization,
            tenantAccessor ?? new TestTenantAccessor("tenant-a"));
    }

    private static CreateRoleEndpoint CreateRolesEndpoint(IRoleManager roleManager)
    {
        var roleAuthorization = Substitute.For<IRoleAuthorizationService>();
        roleAuthorization.CanCreateRoleWithPermissions(Arg.Any<ClaimsPrincipal>(), Arg.Any<IEnumerable<string>?>()).Returns(true);
        var grantValidator = Substitute.For<IPermissionGrantValidator>();
        grantValidator.Validate(Arg.Any<IEnumerable<string>?>()).Returns(PermissionGrantValidationResult.Valid);
        var notifier = new RoleSecurityNotifier(Substitute.For<INotificationSender>(), new TestTenantAccessor("tenant-a"), Substitute.For<ISystemClock>());
        return Factory.Create<CreateRoleEndpoint>(
            context => context.Response.Body = new MemoryStream(),
            roleManager,
            roleAuthorization,
            grantValidator,
            notifier);
    }
}
