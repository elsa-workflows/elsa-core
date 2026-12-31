using System.Security.Claims;
using Elsa.Common.Multitenancy;
using Elsa.Identity.Contracts;
using Elsa.Identity.Entities;
using Elsa.Identity.Models;
using Elsa.Identity.Options;
using Elsa.Identity.Providers;
using MsOptions = Microsoft.Extensions.Options.Options;
using Elsa.Identity.Services;
using Elsa.Testing.Shared.Multitenancy;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using NSubstitute;

namespace Elsa.Identity.UnitTests.Services;

public class PermissionStampValidatorTests
{
    private const string SharedUserName = "admin";
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";

    private readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());
    private readonly IUserProvider _userProvider = Substitute.For<IUserProvider>();
    private readonly IPermissionStampCalculator _calculator = Substitute.For<IPermissionStampCalculator>();
    private readonly IServiceProvider _services;

    public PermissionStampValidatorTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_userProvider);
        services.AddSingleton(_calculator);
        _services = services.BuildServiceProvider();
    }

    private PermissionStampValidator CreateValidator(
        PermissionStampOptions? stampOptions = null,
        ITenantScopeFactory? tenantScopeFactory = null,
        ITenantService? tenantService = null,
        ITenantsProvider? tenantsProvider = null) =>
        new(
            _cache,
            _services.GetRequiredService<IServiceScopeFactory>(),
            MsOptions.Create(stampOptions ?? new PermissionStampOptions { IsEnabled = true }),
            tenantScopeFactory,
            tenantService,
            tenantsProvider);

    private static ClaimsPrincipal Principal(string stamp, string? userId = "user-1", string? userName = SharedUserName, string tenantId = TenantA)
    {
        var claims = new List<Claim>
        {
            new(PermissionStampCalculator.ClaimType, stamp),
            new(TenantPrincipalClaims.BoundTenant, tenantId)
        };

        if (userName is not null)
        {
            claims.Add(new Claim(ClaimTypes.Name, userName));
        }

        if (userId is not null)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Sub, userId));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private void UseUser(string userId, string stamp, string? name = SharedUserName, string tenantId = TenantA)
    {
        var user = new User { Id = userId, Name = name ?? SharedUserName, TenantId = tenantId };

        _userProvider
            .FindAsync(Arg.Is<UserFilter>(x => x.Id == userId && x.TenantId == tenantId), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(user));
        _calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(stamp));
    }

    private void UseNamedUser(string tenantId, string stamp, string userId)
    {
        var user = new User { Id = userId, Name = SharedUserName, TenantId = tenantId };

        _userProvider
            .FindAsync(Arg.Is<UserFilter>(x => x.Name == SharedUserName && x.TenantId == tenantId), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<User?>(user));
        _calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(stamp));
    }

    [Fact]
    public async Task ACurrentStampIsAccepted()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.True(accepted);
    }

    [Fact]
    public async Task AStaleStampIsRejected()
    {
        // Arrange
        UseUser("user-1", "stamp-current");
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-stale"));

        // Assert
        Assert.False(accepted);
    }

    [Fact]
    public async Task ATokenWithoutAStampIsAccepted()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, SharedUserName),
                new Claim(JwtRegisteredClaimNames.Sub, "user-1")
            ],
            "test"));

        // Act
        var accepted = await validator.IsCurrentAsync(principal);

        // Assert
        Assert.True(accepted);
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ATokenWithoutAStampIsRejectedWhenRequireStampIsSet()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator(new PermissionStampOptions { IsEnabled = true, RequireStamp = true });
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, SharedUserName),
                new Claim(JwtRegisteredClaimNames.Sub, "user-1")
            ],
            "test"));

        // Act
        var accepted = await validator.IsCurrentAsync(principal);

        // Assert
        Assert.False(accepted);
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnUnknownUserIsRejected()
    {
        // Arrange
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.False(accepted);
    }

    [Fact]
    public async Task ATokenWithoutASubjectIsLookedUpByName()
    {
        // Arrange
        UseNamedUser(TenantA, "stamp-a", "tenant-a-user");
        var validator = CreateValidator();

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a", userId: null));

        // Assert
        Assert.True(accepted);
    }

    [Fact]
    public async Task OneTenantsCachedStampDoesNotSatisfyAnotherTenantsRevokedToken()
    {
        // Arrange
        // Same name in two tenants, looked up by name (no sub). A cache keyed without the tenant
        // would let tenant A's lookup satisfy a stale token belonging to tenant B.
        UseNamedUser(TenantA, "stamp-a", "tenant-a-user");
        UseNamedUser(TenantB, "stamp-b-current", "tenant-b-user");
        var validator = CreateValidator();

        // Act
        var tenantAAccepted = await validator.IsCurrentAsync(Principal("stamp-a", userId: null, tenantId: TenantA));
        var tenantBAccepted = await validator.IsCurrentAsync(Principal("stamp-b-revoked", userId: null, tenantId: TenantB));

        // Assert
        Assert.True(tenantAAccepted);
        Assert.False(tenantBAccepted);
    }

    [Fact]
    public async Task ValidationIsSkippedWhenDisabled()
    {
        // Arrange
        var validator = CreateValidator(new PermissionStampOptions { IsEnabled = false });

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("anything"));

        // Assert
        Assert.True(accepted);
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AUserStoreExceptionIsNotSwallowed()
    {
        // Arrange
        _userProvider
            .FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>())
            .Returns<Task<User?>>(_ => throw new InvalidOperationException("store unavailable"));
        var validator = CreateValidator();

        // Act
        var act = () => validator.IsCurrentAsync(Principal("stamp-a")).AsTask();

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(act);
    }

    [Fact]
    public async Task TheReleasedConstructorStillValidates()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
#pragma warning disable CS0618
        var validator = new PermissionStampValidator(
            _userProvider,
            _calculator,
            _cache,
            new TestTenantAccessor(),
            MsOptions.Create(new PermissionStampOptions { IsEnabled = true }));
#pragma warning restore CS0618

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.True(accepted);
    }

    [Fact]
    public async Task ADefaultTenantUserWithANullTenantIdIsAccepted()
    {
        // Arrange
        var user = new User { Id = "user-1", Name = SharedUserName };
        var services = new ServiceCollection();
        services.AddSingleton<IUserProvider>(new ConfigurationBasedUserProvider(MsOptions.Create(new UsersOptions { Users = [user] })));
        services.AddSingleton(_calculator);
        var provider = services.BuildServiceProvider();
        _calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult("stamp-a"));
        var validator = new PermissionStampValidator(
            _cache,
            provider.GetRequiredService<IServiceScopeFactory>(),
            MsOptions.Create(new PermissionStampOptions { IsEnabled = true }));

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a", tenantId: Tenant.DefaultTenantId));

        // Assert
        Assert.True(accepted);
    }

    [Fact]
    public async Task ANamedTenantUserIsRejectedForADefaultTenantToken()
    {
        // Arrange
        var user = new User { Id = "user-1", Name = SharedUserName, TenantId = TenantA };
        var services = new ServiceCollection();
        services.AddSingleton<IUserProvider>(new ConfigurationBasedUserProvider(MsOptions.Create(new UsersOptions { Users = [user] })));
        services.AddSingleton(_calculator);
        var provider = services.BuildServiceProvider();
        _calculator.ComputeAsync(user, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult("stamp-a"));
        var validator = new PermissionStampValidator(
            _cache,
            provider.GetRequiredService<IServiceScopeFactory>(),
            MsOptions.Create(new PermissionStampOptions { IsEnabled = true }));

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a", tenantId: Tenant.DefaultTenantId));

        // Assert
        Assert.False(accepted);
    }

    [Fact]
    public async Task AnUnknownTenantIsRejected()
    {
        // Arrange
        var tenantService = Substitute.For<ITenantService>();
        tenantService.FindAsync(TenantA, Arg.Any<CancellationToken>()).Returns((Tenant?)null);
        var validator = CreateValidator(tenantService: tenantService);

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));
        var acceptedAgain = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.False(accepted);
        Assert.False(acceptedAgain);
        await tenantService.Received(1).FindAsync(TenantA, Arg.Any<CancellationToken>());
        await _userProvider.DidNotReceive().FindAsync(Arg.Any<UserFilter>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheTenantScopeReceivesTheResolvedTenant()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionString"] = "tenant-a-db" })
            .Build();
        var tenant = new Tenant { Id = TenantA, Name = "Tenant A", Configuration = configuration };
        var tenantService = Substitute.For<ITenantService>();
        tenantService.FindAsync(TenantA, Arg.Any<CancellationToken>()).Returns(tenant);
        var scopeFactory = new RecordingTenantScopeFactory(_services);
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator(tenantService: tenantService, tenantScopeFactory: scopeFactory);

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.True(accepted);
        Assert.Same(tenant, scopeFactory.LastTenant);
        Assert.Equal("tenant-a-db", scopeFactory.LastTenant!.Configuration["ConnectionString"]);
    }

    [Fact]
    public async Task TheTenantIsResolvedFromTheTenantsProviderWhenTheTenantServiceDoesNotFindIt()
    {
        // Arrange
        var tenant = new Tenant { Id = TenantA, Name = "Tenant A" };
        var tenantService = Substitute.For<ITenantService>();
        tenantService.FindAsync(TenantA, Arg.Any<CancellationToken>()).Returns((Tenant?)null);
        var tenantsProvider = Substitute.For<ITenantsProvider>();
        tenantsProvider.FindAsync(Arg.Is<TenantFilter>(x => x.Id == TenantA), Arg.Any<CancellationToken>()).Returns(tenant);
        var scopeFactory = new RecordingTenantScopeFactory(_services);
        UseUser("user-1", "stamp-a");
        var validator = CreateValidator(tenantService: tenantService, tenantsProvider: tenantsProvider, tenantScopeFactory: scopeFactory);

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.True(accepted);
        Assert.Same(tenant, scopeFactory.LastTenant);
    }

    [Fact]
    public async Task TheTenantScopeReceivesNullWhenNoTenantServiceIsRegistered()
    {
        // Arrange
        UseUser("user-1", "stamp-a");
        var scopeFactory = new RecordingTenantScopeFactory(_services);
        var validator = CreateValidator(tenantScopeFactory: scopeFactory);

        // Act
        var accepted = await validator.IsCurrentAsync(Principal("stamp-a"));

        // Assert
        Assert.True(accepted);
        Assert.Null(scopeFactory.LastTenant);
    }

    private sealed class RecordingTenantScopeFactory(IServiceProvider services) : ITenantScopeFactory
    {
        private readonly ITenantAccessor _accessor = new TestTenantAccessor();

        public Tenant? LastTenant { get; private set; }

        public TenantScope CreateScope(Tenant? tenant)
        {
            LastTenant = tenant;
            var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            return new TenantScope(scope, _accessor, tenant);
        }
    }
}
