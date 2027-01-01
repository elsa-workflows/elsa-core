using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Authorization;
using Elsa.Extensions;
using Elsa.Common;
using Elsa.Common.Multitenancy;
using Elsa.Common.Services;
using Elsa.ExternalAuthentication.Contracts;
using Elsa.ExternalAuthentication.Features;
using Elsa.ExternalAuthentication.IntegrationTests.Broker;
using Elsa.ExternalAuthentication.IntegrationTests.Fixtures;
using Elsa.ExternalAuthentication.Models;
using Elsa.ExternalAuthentication.Options;
using Elsa.ExternalAuthentication.Services;
using Elsa.ExternalAuthentication.Stores.InMemory;
using Elsa.Identity.Contracts;
using Elsa.Tenants.Options;
using Elsa.Mediator.Contracts;
using FastEndpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Elsa.ExternalAuthentication.IntegrationTests.Connections;

[Collection(nameof(EndpointSecurityCollection))]
public class HostConnectionAuthorityTests : IAsyncLifetime
{
    private WebApplication? _app;
    private HttpClient? _client;
    private bool _wasSecurityEnabled;
    private InMemoryIdentityProviderConnectionStore _store = null!;
    private InMemoryConnectionRegistryVersionStore _registryVersions = null!;
    private InMemoryConnectionObservationStore _observations = null!;
    private InMemoryPreviewResultStore _previewResults = null!;
    private IExternalAuthenticationHandleHasher _handleHasher = null!;
    private IExternalAuthenticationSessionStore _sessions = null!;
    private TestAdapter _adapter = null!;
    private TestManagedSecretBindingWriter _managedSecretWriter = null!;
    private ClaimsPrincipal _currentUser = new(new ClaimsIdentity());
    private readonly TestTenancyStatus _tenancy = new();
    private readonly List<string> _hostAdministratorTenantIds = [];

    public async Task InitializeAsync()
    {
        _wasSecurityEnabled = EndpointSecurityOptions.SecurityIsEnabled;
        EndpointSecurityOptions.SecurityIsEnabled = true;

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(_ => { });
        builder.Services.AddElsaAuthorization();
        builder.Services.AddFastEndpoints(options =>
        {
            options.Assemblies = [typeof(ExternalAuthenticationFeature).Assembly];
            options.Filter = endpoint =>
                endpoint.Namespace is "Elsa.ExternalAuthentication.Endpoints.Connections"
                    or "Elsa.ExternalAuthentication.Endpoints.Previews";
        });
        builder.Services.Configure<ExternalAuthenticationOptions>(options =>
        {
            options.EnableDatabaseConnections = true;
            options.AllowedAdapterTypes = [];
            options.AllowedUnlinkedIdentityPolicyTypes = [];
            options.AllowedPermissionGrantSourceTypes = [];
            options.FinalLoginPathGuard.IsEnabled = false;
            options.Redirects.ExternalCallbackBaseUri = new Uri("https://elsa.example/elsa/api/");
            options.HostAdministratorTenantIds = _hostAdministratorTenantIds;
        });

        var clock = new Elsa.Common.Services.SystemClock();
        _store = new InMemoryIdentityProviderConnectionStore();
        _registryVersions = new InMemoryConnectionRegistryVersionStore();
        _observations = new InMemoryConnectionObservationStore();
        _previewResults = new InMemoryPreviewResultStore(clock);
        _handleHasher = new HmacExternalAuthenticationHandleHasher();
        _sessions = Substitute.For<IExternalAuthenticationSessionStore>();
        _adapter = new TestAdapter();
        _managedSecretWriter = new TestManagedSecretBindingWriter();
        var dataProtection = new EphemeralDataProtectionProvider();

        builder.Services.AddSingleton<Func<ClaimsPrincipal>>(() => _currentUser);
        builder.Services.AddSingleton<ITenancyStatus>(_tenancy);
        builder.Services.AddSingleton<Elsa.Common.ISystemClock>(clock);
        builder.Services.AddSingleton<IIdentityProviderConnectionStore>(_store);
        builder.Services.AddSingleton<IIdentityProviderConnectionRegistry>(new HostOnlyConnectionRegistry(_store));
        builder.Services.AddSingleton<IConnectionRegistryVersionStore>(_registryVersions);
        builder.Services.AddSingleton<IConnectionObservationStore>(_observations);
        builder.Services.AddSingleton<ConnectionRevisionCalculator>();
        builder.Services.AddSingleton<IExternalAuthenticationAdapterRegistry>(new SingleAdapterRegistry(_adapter));
        builder.Services.AddSingleton<IAdapterSettingsMigrationService>(new PassthroughMigrationService());
        builder.Services.AddSingleton<IIdentityProviderConnectionValidityAssessor, IdentityProviderConnectionValidityAssessor>();
        builder.Services.AddSingleton<IUnlinkedIdentityPolicyRegistry>(Substitute.For<IUnlinkedIdentityPolicyRegistry>());
        builder.Services.AddSingleton<IExternalUserMatcherRegistry>(Substitute.For<IExternalUserMatcherRegistry>());
        builder.Services.AddSingleton<IPermissionGrantSourceRegistry>(Substitute.For<IPermissionGrantSourceRegistry>());
        builder.Services.AddSingleton<IPermissionDelegationAuthorizer>(Substitute.For<IPermissionDelegationAuthorizer>());
        builder.Services.AddSingleton<IRoleAuthorizationService>(Substitute.For<IRoleAuthorizationService>());
        builder.Services.AddSingleton<INotificationSender>(Substitute.For<INotificationSender>());
        builder.Services.AddSingleton(_sessions);
        builder.Services.AddSingleton<IManagedSecretBindingWriter>(_managedSecretWriter);
        builder.Services.AddSingleton<ISecretBindingResolver>(new TestSecretBindingResolver());
        builder.Services.AddSingleton<IExternalAuthenticationHandleHasher>(_handleHasher);
        builder.Services.AddSingleton<IExternalAuthenticationStateStore>(new InMemoryExternalAuthenticationStateStore(clock));
        builder.Services.AddSingleton<IPreviewResultStore>(_previewResults);
        builder.Services.AddSingleton<IDataProtectionProvider>(dataProtection);
        builder.Services.AddSingleton<IExternalIdentityProvisioner>(Substitute.For<IExternalIdentityProvisioner>());
        builder.Services.AddSingleton<IPermissionGrantResolver>(Substitute.For<IPermissionGrantResolver>());
        builder.Services.AddSingleton<ExternalAuthenticationSecurityNotifier>();
        builder.Services.AddSingleton(sp => new ExternalAuthenticationCallbackTenant(
            dataProtection,
            new BrokerSecurityTests.AnyIdTenantFinder(),
            sp.GetRequiredService<ITenantAccessor>()));

        var tenantAccessor = Substitute.For<ITenantAccessor>();
        tenantAccessor.TenantId.Returns("tenant-a");
        builder.Services.AddSingleton(tenantAccessor);

        builder.Services.AddScoped<IdentityProviderConnectionManagementService>();
        builder.Services.AddScoped<ConnectionTestService>();
        builder.Services.AddScoped<PreviewSignInService>();

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseFastEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        EndpointSecurityOptions.SecurityIsEnabled = _wasSecurityEnabled;
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

[Fact]
    public async Task TenantBoundAdministratorIsRefusedWhenTenancyOptionsEnabledWithoutTenantsFeature()
    {
        var currentUser = CreateTenantBoundActor("tenant-a", includesHostClaim: false);
        var store = new InMemoryIdentityProviderConnectionStore();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddFastEndpoints(options =>
        {
            options.Assemblies = [typeof(ExternalAuthenticationFeature).Assembly];
            options.Filter = endpoint => endpoint.Namespace is "Elsa.ExternalAuthentication.Endpoints.Connections";
        });
        builder.Services.AddExternalAuthenticationServices(options =>
        {
            options.EnableDatabaseConnections = true;
            options.AllowedAdapterTypes = [];
            options.AllowedUnlinkedIdentityPolicyTypes = [];
            options.AllowedPermissionGrantSourceTypes = [];
            options.FinalLoginPathGuard.IsEnabled = false;
            options.Redirects.ExternalCallbackBaseUri = new Uri("https://elsa.example/elsa/api/");
        });
        builder.Services.Configure<TenantsOptions>(options => options.IsEnabled = true);
        builder.Services.AddSingleton<Func<ClaimsPrincipal>>(() => currentUser);
        builder.Services.AddSingleton<IIdentityProviderConnectionStore>(store);
        builder.Services.AddSingleton<IExternalAuthenticationAdapterRegistry>(new SingleAdapterRegistry(new TestAdapter()));
        builder.Services.AddSingleton<IAdapterSettingsMigrationService>(new PassthroughMigrationService());
        builder.Services.AddSingleton<IRoleAuthorizationService>(Substitute.For<IRoleAuthorizationService>());
        builder.Services.AddSingleton<IUserProvider>(Substitute.For<IUserProvider>());
        builder.Services.AddSingleton<IRoleProvider>(Substitute.For<IRoleProvider>());
        builder.Services.AddSingleton<INotificationSender>(Substitute.For<INotificationSender>());
        builder.Services.AddSingleton<Elsa.Common.ISystemClock>(new Elsa.Common.Services.SystemClock());

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseFastEndpoints();
        await app.StartAsync();

        using var client = app.GetTestClient();
        var response = await client.PostAsJsonAsync("/external-authentication/connections", CreateConnectionRequest("other-idp"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty((await store.FindAsync(new())).Items);
    }

    [Fact]
    public async Task StudioAdminCanManageHostConnectionsWhenTenancyIsOff()
    {
        _tenancy.IsEnabled = false;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        _currentUser = CreateStudioAdmin();

        await AssertCallerCanManageHostConnectionsAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TenantBoundAdministratorCannotMutateHostConnections(bool includesHostClaim)
    {
        _tenancy.IsEnabled = true;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        await SeedPreviewResultAsync("existing-preview", "tenant-admin");
        _currentUser = CreateTenantBoundActor("tenant-a", includesHostClaim);

        await AssertCallerIsRefusedHostMutationsAsync();
    }

    [Fact]
    public async Task DefaultTenantAdministratorIsRefusedWhenOptionIsEmpty()
    {
        _tenancy.IsEnabled = true;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        await SeedPreviewResultAsync("existing-preview", "studio-admin");
        _currentUser = CreateStudioAdmin();

        await AssertCallerIsRefusedHostMutationsAsync();
    }

    [Fact]
    public async Task WildcardPrincipalWithoutHostAdministratorClaimIsDeniedWhenTenancyIsOn()
    {
        _tenancy.IsEnabled = true;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        _currentUser = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "wildcard-user"),
            new Claim(PermissionNames.ClaimType, PermissionNames.All)
        ], TestAuthHandler.SchemeName));

        var create = await _client!.PostAsJsonAsync("/external-authentication/connections", CreateConnectionRequest("other-idp"));
        var test = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/test", "\"1\"");
        var preview = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/preview", "\"1\"");

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, test.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, preview.StatusCode);
        Assert.Single((await _store.FindAsync(new())).Items);
        Assert.Equal(0, _adapter.TestCallCount);
    }

    [Fact]
    public async Task ManagementAndPreviewServicesRejectTenantBoundPrincipalDirectly()
    {
        _tenancy.IsEnabled = true;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        await SeedPreviewResultAsync("existing-preview", "tenant-admin");
        var tenantBoundActor = CreateTenantBoundActor("tenant-a", includesHostClaim: false);

        using var scope = _app!.Services.CreateScope();
        var management = scope.ServiceProvider.GetRequiredService<IdentityProviderConnectionManagementService>();
        var connectionTests = scope.ServiceProvider.GetRequiredService<ConnectionTestService>();
        var previews = scope.ServiceProvider.GetRequiredService<PreviewSignInService>();

        var createCandidate = new IdentityProviderConnection
        {
            Key = "direct-create",
            TenantId = ConnectionScope.HostTenantId,
            AdapterType = "test",
            AdapterSettingsVersion = 1,
            AdapterSettings = JsonDocument.Parse("{\"valid\":true}").RootElement.Clone(),
            DisplayName = "Direct Create",
            ClaimProjection = ClaimProjection.Empty
        };
        var updateCandidate = new IdentityProviderConnection
        {
            Key = "host-oidc",
            TenantId = ConnectionScope.HostTenantId,
            AdapterType = "test",
            AdapterSettingsVersion = 1,
            AdapterSettings = JsonDocument.Parse("{\"valid\":true}").RootElement.Clone(),
            DisplayName = "Direct Update",
            ClaimProjection = ClaimProjection.Empty
        };

        var createResult = await management.CreateAsync(createCandidate, tenantBoundActor, "tenant-a", confirmUnsafeSettings: false);
        var updateResult = await management.UpdateAsync("host-oidc", updateCandidate, 1, tenantBoundActor, "tenant-a", confirmUnsafeSettings: false);
        var lifecycleResult = await management.ChangeLifecycleAsync("host-oidc", ConnectionLifecycle.Disabled, 1, tenantBoundActor, "tenant-a", revokeActiveSessions: true);
        var testResult = await connectionTests.TestAsync("host-oidc", 1, "tenant-a", tenantBoundActor);
        var previewInitResult = await previews.InitiateAsync("host-oidc", 1, "tenant-a", tenantBoundActor);
        var previewTakeResult = await previews.TakeResultAsync("existing-preview", "tenant-a", tenantBoundActor);

        Assert.IsType<ManagementConnectionMutationResult.Forbidden>(createResult);
        Assert.IsType<ManagementConnectionMutationResult.Forbidden>(updateResult);
        Assert.IsType<ManagementConnectionMutationResult.Forbidden>(lifecycleResult);
        Assert.IsType<ConnectionTestOperationResult.Forbidden>(testResult);
        Assert.IsType<PreviewInitiationResult.Forbidden>(previewInitResult);
        Assert.IsType<TakeResult<PreviewResult>.NotFound>(previewTakeResult);

        var persisted = Assert.IsType<IdentityProviderConnection>(await _store.FindByIdAsync("host-oidc"));
        Assert.Equal("Host OIDC", persisted.DisplayName);
        Assert.True(persisted.IsEnabled);
        Assert.Equal(0, _adapter.TestCallCount);
        await _sessions.DidNotReceiveWithAnyArgs().RevokeActiveForConnectionAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task HostAdministratorWithoutBoundTenantCanManageTestAndPreviewHostConnections()
    {
        _tenancy.IsEnabled = true;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        _currentUser = CreateHostActor();

        await AssertCallerCanManageHostConnectionsAsync();
    }

    [Fact]
    public async Task ListedHostAdministratorTenantCanManageHostConnections()
    {
        _tenancy.IsEnabled = true;
        _hostAdministratorTenantIds.Add("tenant-a");
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        _currentUser = CreateTenantBoundActor("tenant-a", includesHostClaim: false);

        await AssertCallerCanManageHostConnectionsAsync();
    }

    [Fact]
    public async Task DefaultTenantListedInHostAdministratorTenantIdsCanManage()
    {
        _tenancy.IsEnabled = true;
        _hostAdministratorTenantIds.Add("");
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        _currentUser = CreateStudioAdmin();

        await AssertCallerCanManageHostConnectionsAsync();
    }

    [Fact]
    public async Task TenantBIsRefusedWhileDefaultTenantIsListed()
    {
        _tenancy.IsEnabled = true;
        _hostAdministratorTenantIds.Add("");
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        await SeedPreviewResultAsync("existing-preview", "tenant-admin");
        _currentUser = CreateTenantBoundActor("tenant-b", includesHostClaim: false);

        await AssertCallerIsRefusedHostMutationsAsync();
    }

    [Fact]
    public async Task TenantBoundAdministratorCanStillListGetAndValidateHostConnections()
    {
        _tenancy.IsEnabled = true;
        await SeedHostConnectionAsync("host-oidc", "host-oidc");
        _currentUser = CreateTenantBoundActor("tenant-a", includesHostClaim: false);

        var list = await _client!.GetAsync("/external-authentication/connections");
        var get = await _client.GetAsync("/external-authentication/connections/host-oidc");
        var validate = await _client.PostAsync("/external-authentication/connections/host-oidc/validate", null);

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(HttpStatusCode.OK, validate.StatusCode);
    }

    [Fact]
    public async Task AnonymousPreviewAuthorizeAndCallbackRemainReachable()
    {
        _tenancy.IsEnabled = true;
        _currentUser = new ClaimsPrincipal(new ClaimsIdentity());

        var authorize = await _client!.GetAsync("/external-authentication/previews/missing-handle/authorize");
        var callback = await _client.GetAsync("/external-authentication/previews/callback/host-oidc");

        Assert.Equal(HttpStatusCode.Gone, authorize.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, callback.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, authorize.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, authorize.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, callback.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, callback.StatusCode);
    }

    private async Task AssertCallerIsRefusedHostMutationsAsync()
    {
        var create = await _client!.PostAsJsonAsync("/external-authentication/connections", CreateConnectionRequest("other-idp"));
        var update = await SendWithIfMatchAsync(HttpMethod.Put, "/external-authentication/connections/host-oidc", "\"1\"", CreateConnectionRequest("host-oidc", "Updated"));
        var enable = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/enable", "\"1\"");
        var disable = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/disable?revokeActiveSessions=true", "\"1\"");
        var archive = await SendWithIfMatchAsync(HttpMethod.Delete, "/external-authentication/connections/host-oidc", "\"1\"");
        var restore = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/restore", "\"1\"");
        var replaceSecret = await SendWithIfMatchAsync(HttpMethod.Put, "/external-authentication/connections/host-oidc/secret-bindings/clientSecret/managed", "\"1\"", new { resolverType = "test-managed", value = "other-secret" });
        var removeSecret = await SendWithIfMatchAsync(HttpMethod.Delete, "/external-authentication/connections/host-oidc/secret-bindings/clientSecret", "\"1\"");
        var test = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/test", "\"1\"");
        var initiatePreview = await SendWithIfMatchAsync(HttpMethod.Post, "/external-authentication/connections/host-oidc/preview", "\"1\"");
        var getPreview = await _client.GetAsync("/external-authentication/previews/existing-preview");

        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, enable.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, disable.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, archive.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, restore.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, replaceSecret.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, removeSecret.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, test.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, initiatePreview.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, getPreview.StatusCode);

        var persisted = Assert.IsType<IdentityProviderConnection>(await _store.FindByIdAsync("host-oidc"));
        Assert.Equal("Host OIDC", persisted.DisplayName);
        Assert.True(persisted.IsEnabled);
        Assert.Null(persisted.ArchivedAt);
        Assert.Equal(1, persisted.Revision);
        Assert.True(persisted.SecretBindings.ContainsKey("clientSecret"));
        Assert.Single((await _store.FindAsync(new())).Items);
        Assert.Equal(0, _adapter.TestCallCount);
        Assert.Equal(0, _managedSecretWriter.StageCallCount);
        Assert.Null(await _observations.FindLatestAsync("host-oidc"));
        await _sessions.DidNotReceiveWithAnyArgs().RevokeActiveForConnectionAsync(default!, default!, default, default);
    }

    private async Task AssertCallerCanManageHostConnectionsAsync()
    {
        var list = await _client!.GetAsync("/external-authentication/connections");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        var get = await _client.GetAsync("/external-authentication/connections/host-oidc");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);

        var create = await _client.PostAsJsonAsync("/external-authentication/connections", CreateConnectionRequest("host-created"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var createdJson = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var createdId = createdJson.RootElement.GetProperty("id").GetString()!;

        var update = await SendWithIfMatchAsync(HttpMethod.Put, $"/external-authentication/connections/{createdId}", "\"1\"", CreateConnectionRequest("host-created", "Host Updated"));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var enable = await SendWithIfMatchAsync(HttpMethod.Post, $"/external-authentication/connections/{createdId}/enable", "\"2\"");
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);

        var test = await SendWithIfMatchAsync(HttpMethod.Post, $"/external-authentication/connections/{createdId}/test", "\"3\"");
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        Assert.True(_adapter.TestCallCount > 0);

        var preview = await SendWithIfMatchAsync(HttpMethod.Post, $"/external-authentication/connections/{createdId}/preview", "\"3\"");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);

        var replaceSecret = await SendWithIfMatchAsync(HttpMethod.Put, $"/external-authentication/connections/{createdId}/secret-bindings/clientSecret/managed", "\"3\"", new { resolverType = "test-managed", value = "host-secret" });
        Assert.Equal(HttpStatusCode.OK, replaceSecret.StatusCode);

        var removeSecret = await SendWithIfMatchAsync(HttpMethod.Delete, $"/external-authentication/connections/{createdId}/secret-bindings/clientSecret", "\"4\"");
        Assert.Equal(HttpStatusCode.OK, removeSecret.StatusCode);

        var disable = await SendWithIfMatchAsync(HttpMethod.Post, $"/external-authentication/connections/{createdId}/disable", "\"5\"");
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);

        var archive = await SendWithIfMatchAsync(HttpMethod.Delete, $"/external-authentication/connections/{createdId}", "\"6\"");
        Assert.Equal(HttpStatusCode.OK, archive.StatusCode);

        var restore = await SendWithIfMatchAsync(HttpMethod.Post, $"/external-authentication/connections/{createdId}/restore", "\"7\"");
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
    }

    private async Task<HttpResponseMessage> SendWithIfMatchAsync(HttpMethod method, string uri, string ifMatch, object? body = null)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _client!.SendAsync(request);
    }

    private async Task SeedHostConnectionAsync(string id, string key)
    {
        var connection = new IdentityProviderConnection
        {
            Id = id,
            TenantId = ConnectionScope.HostTenantId,
            Key = key,
            AdapterType = "test",
            AdapterSettingsVersion = 1,
            AdapterSettings = JsonDocument.Parse("{\"valid\":true}").RootElement.Clone(),
            SecretBindings = new Dictionary<string, SecretBinding>(StringComparer.Ordinal)
            {
                ["clientSecret"] = new("test-managed", "seeded-secret", Ownership: SecretBindingOwnership.Managed)
            },
            DisplayName = "Host OIDC",
            IsEnabled = true,
            ClaimProjection = ClaimProjection.Empty,
            MaterialRevision = "material-" + id,
            Revision = 1
        };
        await _store.CreateAsync(connection);
    }

    private async Task SeedPreviewResultAsync(string rawHandle, string administratorId)
    {
        var preview = new PreviewResult(
            _handleHasher.Hash(rawHandle),
            administratorId,
            "tenant-a",
            "host-oidc",
            "material-host-oidc",
            "https://issuer.example",
            "su***ct",
            new Dictionary<string, IReadOnlyCollection<string>>(),
            "would_reject_unlinked_identity",
            [],
            [],
            DateTimeOffset.UtcNow.AddMinutes(5),
            null);
        await _previewResults.SaveAsync(preview);
    }

    private static ClaimsPrincipal CreateTenantBoundActor(string tenantId, bool includesHostClaim)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "tenant-admin"),
            new(PermissionNames.ClaimType, PermissionNames.All),
            new(TenantPrincipalClaims.BoundTenant, tenantId)
        };
        if (includesHostClaim)
        {
            claims.Add(new Claim(TenantPrincipalClaims.HostAdministrator, "true"));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, TestAuthHandler.SchemeName));
    }

    private static ClaimsPrincipal CreateStudioAdmin() => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, "studio-admin"),
        new Claim(PermissionNames.ClaimType, PermissionNames.All),
        new Claim(TenantPrincipalClaims.BoundTenant, "")
    ], TestAuthHandler.SchemeName));

    private static ClaimsPrincipal CreateHostActor() => new(new ClaimsIdentity(
    [
        new Claim(ClaimTypes.NameIdentifier, "host-admin"),
        new Claim(PermissionNames.ClaimType, PermissionNames.All),
        new Claim(TenantPrincipalClaims.HostAdministrator, "true")
    ], TestAuthHandler.SchemeName));

    private static object CreateConnectionRequest(string key, string displayName = "Contoso") => new
    {
        key,
        scope = new { kind = "host" },
        adapterType = "test",
        adapterSettingsVersion = 1,
        adapterSettings = new { valid = true },
        displayName,
        order = 10,
        claimProjection = new { allowedClaimTypes = Array.Empty<string>(), redactedClaimTypes = Array.Empty<string>(), maximumClaimCount = 0, maximumValueLength = 0, maximumTotalBytes = 0 },
        upstreamLogoutMode = "disabled",
        confirmUnsafeSettings = false,
        overridesConfigurationConnection = false
    };

    private sealed class TestTenancyStatus : ITenancyStatus
    {
        public bool IsEnabled { get; set; }
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        Func<ClaimsPrincipal> principalProvider)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = principalProvider();
            return Task.FromResult(principal.Identity?.IsAuthenticated == true
                ? AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName))
                : AuthenticateResult.NoResult());
        }
    }

    private sealed class HostOnlyConnectionRegistry(IIdentityProviderConnectionStore store) : IIdentityProviderConnectionRegistry
    {
        public async ValueTask<EffectiveConnectionRegistry> GetAsync(string targetTenantId, CancellationToken cancellationToken = default)
        {
            var rows = await store.FindAsync(new(), cancellationToken);
            var connections = rows.Items
                .Where(x => x.TenantId == ConnectionScope.HostTenantId)
                .Select(x => new EffectiveIdentityProviderConnection(x, ConnectionSourceOwnership.Database, ConnectionScope.Host, ConnectionValidity.Valid, false, "database"))
                .ToArray();
            return new EffectiveConnectionRegistry(connections, [], "1");
        }

        public async ValueTask<EffectiveIdentityProviderConnection?> FindByKeyAsync(string targetTenantId, string key, CancellationToken cancellationToken = default) =>
            (await GetAsync(targetTenantId, cancellationToken)).Connections.FirstOrDefault(x => string.Equals(x.Connection.Key, key, StringComparison.Ordinal));

        public async ValueTask<EffectiveIdentityProviderConnection?> FindByIdAsync(string targetTenantId, string connectionId, CancellationToken cancellationToken = default) =>
            (await GetAsync(targetTenantId, cancellationToken)).Connections.FirstOrDefault(x => string.Equals(x.Connection.Id, connectionId, StringComparison.Ordinal));
    }

    private sealed class SingleAdapterRegistry(IExternalAuthenticationAdapter adapter) : IExternalAuthenticationAdapterRegistry
    {
        public IReadOnlyCollection<ExternalAuthenticationAdapterDescriptor> ListDescriptors() => [adapter.Describe()];
        public bool TryGet(string type, out IExternalAuthenticationAdapter resolved)
        {
            resolved = adapter;
            return string.Equals(type, adapter.Type, StringComparison.Ordinal);
        }
    }

    private sealed class PassthroughMigrationService : IAdapterSettingsMigrationService
    {
        public ValueTask<AdapterSettingsMigrationResult> MigrateAsync(string adapterType, int settingsVersion, JsonElement settings, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AdapterSettingsMigrationResult(settingsVersion, settings.Clone(), false));
    }

    private sealed class TestAdapter : IExternalAuthenticationAdapter
    {
        public int TestCallCount { get; private set; }
        public string Type => "test";

        public ExternalAuthenticationAdapterDescriptor Describe() => new(
            Type,
            "Test",
            "Test adapter",
            1,
            [new SettingFieldDescriptor("clientSecret", "Client secret", "Secret", "secret", false, "secret", null, [], new SettingFieldValidation(), true, false, null, null, true)],
            new ExternalAuthenticationAdapterCapabilities(true, true, false),
            null);

        public ValueTask<ConnectionValidationResult> ValidateAsync(ConnectionValidationContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ConnectionValidationResult(true, [], []));

        public ValueTask<ExternalAuthorizationRequest> CreateAuthorizationRequestAsync(ExternalAuthorizationContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ExternalAuthorizationRequest(new Uri("https://provider.example/authorize"), []));

        public ValueTask<ExternalAuthenticationResult> AuthenticateCallbackAsync(ExternalCallbackContext context, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<ConnectionTestResult> TestAsync(ConnectionTestContext context, CancellationToken cancellationToken = default)
        {
            TestCallCount++;
            return ValueTask.FromResult(new ConnectionTestResult(ConnectionObservationStatus.Succeeded, "connectivity", "Reachable", []));
        }

        public ValueTask<ExternalLogoutRequest?> CreateLogoutRequestAsync(ExternalLogoutContext context, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestManagedSecretBindingWriter : IManagedSecretBindingWriter
    {
        private int _sequence;
        public int StageCallCount => _sequence;
        public string ResolverType => "test-managed";
        public string DisplayName => "Test managed secrets";

        public ValueTask<SecretBinding> StageAsync(ManagedSecretBindingWriteRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new SecretBinding(ResolverType, $"staged-{Interlocked.Increment(ref _sequence)}", Ownership: SecretBindingOwnership.Managed));

        public ValueTask RemoveAsync(SecretBinding binding, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    private sealed class TestSecretBindingResolver : ISecretBindingResolver
    {
        public string Type => "test-managed";
        public ValueTask<SecretBindingState> GetStateAsync(SecretBinding binding, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new SecretBindingState(true, true));
        public ValueTask<ResolvedSecretBinding> ResolveAsync(SecretBinding binding, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ResolvedSecretBinding(new SensitiveString("secret"), "test"));
    }
}
